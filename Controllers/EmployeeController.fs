namespace PackstationFsharp.Controllers

open System
open System.Threading.Tasks
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Mvc
open Microsoft.AspNetCore.Routing
open PackstationFsharp.Models
open PackstationFsharp.Repositories

type EmployeeController(
    parcelRepository: IParcelRepository,
    lockerRepository: ILockerRepository,
    userRepository: IUserRepository,
    emailSender: IEmailSender,
    servoControl: ServoControl
) =
    inherit Controller()

    member private this.CurrentUserId() =
        this.HttpContext.Session.GetString("UserId") |> Option.ofObj |> Option.defaultValue ""

    member private this.RequireLogin() =
        not (String.IsNullOrEmpty(this.CurrentUserId()))

    member this.Dashboard() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! allParcels = parcelRepository.GetAllParcelsAsync()
                let count status = allParcels |> Seq.filter (fun p -> p.Status = status) |> Seq.length

                this.ViewData.["Created"] <- box (count ParcelStatus.Created)
                this.ViewData.["InTransit"] <- box (count ParcelStatus.InTransit)
                this.ViewData.["Deposited"] <- box (count ParcelStatus.Deposited)
                this.ViewData.["AwaitingPickup"] <- box (count ParcelStatus.AwaitingPickup)
                this.ViewData.["PickedUp"] <- box (count ParcelStatus.PickedUp)

                let latest =
                    ResizeArray(allParcels |> Seq.sortByDescending (fun p -> p.CreatedAt) |> Seq.truncate 50)

                return this.View(latest) :> IActionResult
        }

    [<HttpGet>]
    member this.Parcels() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! parcels = parcelRepository.GetAllParcelsAsync()

                let sorted =
                    ResizeArray(parcels |> Seq.sortByDescending (fun p -> p.CreatedAt))

                return this.View(sorted) :> IActionResult
        }

    /// Makes sure the packstation has the 16 compartments that are wired to servo 0..15.
    member private this.EnsureCompartments(lockerId: string) : Task<unit> =
        task {
            let! existing = lockerRepository.GetCompartmentsByLockerAsync(lockerId)

            for number in 1..16 do
                if not (existing |> Seq.exists (fun c -> c.CompartmentNumber = number)) then
                    let compartment = Compartment()
                    compartment.CompartmentId <- Guid.NewGuid().ToString()
                    compartment.LockerId <- lockerId
                    compartment.CompartmentNumber <- number
                    compartment.Status <- CompartmentStatus.Free
                    do! lockerRepository.AddCompartmentAsync(compartment)
        }

    [<HttpGet>]
    member this.Deposit(trackingNumber: string) : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! lockersList = lockerRepository.GetAllLockersAsync()
                let mutable lockers = lockersList

                // Ensure at least one locker exists
                if lockers.Count = 0 then
                    let locker = Locker()
                    locker.LockerId <- Guid.NewGuid().ToString()
                    locker.LockerName <- "Packstation 1"
                    locker.Address <- "Hauptstraße 1"
                    locker.IpAddress <- "127.0.0.1"
                    locker.Port <- 5001
                    locker.ApiKey <- Guid.NewGuid().ToString("N")
                    locker.Status <- LockerStatus.Active
                    locker.UseSimulation <- true
                    locker.CreatedAt <- DateTime.Now
                    do! lockerRepository.AddLockerAsync(locker)

                    let! refreshed = lockerRepository.GetAllLockersAsync()
                    lockers <- refreshed

                // Every packstation gets compartments 1..16 mapped to servo 0..15
                for locker in lockers do
                    do! this.EnsureCompartments(locker.LockerId)

                let! compartments =
                    task {
                        let all = ResizeArray<Compartment>()

                        for locker in lockers do
                            let! comps = lockerRepository.GetCompartmentsByLockerAsync(locker.LockerId)
                            all.AddRange(comps)

                        return all
                    }

                this.ViewData.["Lockers"] <- box lockers
                this.ViewData.["Compartments"] <- box compartments

                if String.IsNullOrEmpty(trackingNumber) then
                    return this.View() :> IActionResult
                else
                    let! parcel = parcelRepository.GetParcelByTrackingAsync(trackingNumber)

                    match parcel with
                    | None ->
                        this.TempData.["Error"] <- box "Paket nicht gefunden."
                        return this.View() :> IActionResult
                    | Some p ->
                        this.ViewData.["Parcel"] <- box p
                        return this.View() :> IActionResult
        }

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.Deposit(trackingNumber: string, lockerId: string, compartmentId: string) : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! parcel = parcelRepository.GetParcelByTrackingAsync(trackingNumber)

                let backToDeposit () =
                    let routeValues = RouteValueDictionary()
                    routeValues.["trackingNumber"] <- trackingNumber
                    this.RedirectToAction("Deposit", routeValues) :> IActionResult

                match parcel with
                | None ->
                    this.TempData.["Error"] <- box "Paket nicht gefunden."
                    return backToDeposit ()
                | Some p ->
                    // The employee selects the exact compartment. If an older form only
                    // sent a lockerId, fall back to the first free compartment.
                    let! compartmentOpt =
                        task {
                            if not (String.IsNullOrEmpty(compartmentId)) then
                                return! lockerRepository.GetCompartmentByIdAsync(compartmentId)
                            elif not (String.IsNullOrEmpty(lockerId)) then
                                return! lockerRepository.GetFreeCompartmentAsync(lockerId)
                            else
                                return None
                        }

                    match compartmentOpt with
                    | None ->
                        this.TempData.["Error"] <- box "Bitte wählen Sie ein Fach aus."
                        return backToDeposit ()
                    | Some compartment when compartment.Status <> CompartmentStatus.Free ->
                        this.TempData.["Error"] <-
                            box $"Fach {compartment.CompartmentNumber} ist bereits belegt. Bitte wählen Sie ein freies Fach."

                        return backToDeposit ()
                    | Some compartment ->
                        let targetLockerId = compartment.LockerId
                        let! locker = lockerRepository.GetLockerByIdAsync(targetLockerId)

                        p.Status <- ParcelStatus.Deposited
                        p.LockerId <- targetLockerId
                        p.CompartmentId <- compartment.CompartmentId
                        p.DepositedByEmployeeId <- this.CurrentUserId()
                        p.DepositedAt <- Nullable(DateTime.Now)
                        do! parcelRepository.UpdateParcelAsync(p)
                        do! lockerRepository.UpdateCompartmentStatusAsync(compartment.CompartmentId, CompartmentStatus.Occupied, p.ParcelId)

                        // Open exactly the chosen compartment (compartment 1 -> servo 0, ... 16 -> servo 15)
                        servoControl.OpenServo(compartment.ServoChannel)

                        // Send email to recipient
                        if not (String.IsNullOrEmpty(p.RecipientEmail)) then
                            let lockerName =
                                match locker with
                                | Some l -> l.LockerName
                                | None -> null

                            let lockerAddress =
                                match locker with
                                | Some l -> l.Address
                                | None -> null

                            let body =
                                $"""<h2>Ihr Paket ist in der Packstation angekommen</h2>
                                <p>Trackingnummer: {p.TrackingNumber}</p>
                                <p>Packstation: {lockerName}</p>
                                <p>Adresse: {lockerAddress}</p>
                                <p>Fachnummer: {compartment.CompartmentNumber}</p>
                                <p>Bitte bestätigen Sie den Erhalt in Ihrem Konto, um den Abholcode zu erhalten.</p>"""

                            do! emailSender.SendEmailAsync(p.RecipientEmail, "Packstation - Paket bereit zur Abholung", body)

                        this.TempData.["Message"] <-
                            box $"Paket erfolgreich in Fach {compartment.CompartmentNumber} (Servo {compartment.ServoChannel}) eingelegt."

                        return this.RedirectToAction("Parcels") :> IActionResult
        }

    member this.InTransit() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! parcels = parcelRepository.GetParcelsByStatusAsync(ParcelStatus.InTransit)
                return this.View(parcels) :> IActionResult
        }

    member this.Deposited() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! parcels = parcelRepository.GetParcelsByStatusAsync(ParcelStatus.Deposited)
                return this.View(parcels) :> IActionResult
        }

    member this.AwaitingPickup() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! parcels = parcelRepository.GetParcelsByStatusAsync(ParcelStatus.AwaitingPickup)
                return this.View(parcels) :> IActionResult
        }
