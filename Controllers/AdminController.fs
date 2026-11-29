namespace PackstationFsharp.Controllers

open System
open System.Threading.Tasks
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Mvc
open Microsoft.AspNetCore.Routing
open PackstationFsharp.Models
open PackstationFsharp.Repositories

type AdminController(
    userRepository: IUserRepository,
    lockerRepository: ILockerRepository,
    parcelRepository: IParcelRepository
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
                let! users = userRepository.GetAllUsersAsync()
                let! parcels = parcelRepository.GetAllParcelsAsync()
                let! lockers = lockerRepository.GetAllLockersAsync()
                this.ViewData.["UserCount"] <- box users.Count
                this.ViewData.["ParcelCount"] <- box parcels.Count
                this.ViewData.["LockerCount"] <- box lockers.Count
                return this.View(ResizeArray(parcels |> Seq.truncate 20)) :> IActionResult
        }

    member this.Users() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! users = userRepository.GetAllUsersAsync()
                return this.View(users) :> IActionResult
        }

    member this.Lockers() : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! lockers = lockerRepository.GetAllLockersAsync()
                return this.View(lockers) :> IActionResult
        }

    [<HttpGet>]
    member this.CreateLocker() : IActionResult =
        if not (this.RequireLogin()) then
            this.RedirectToAction("Login", "User") :> IActionResult
        else
            this.View(Locker()) :> IActionResult

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.CreateLocker(locker: Locker) : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                locker.LockerId <- Guid.NewGuid().ToString()
                locker.ApiKey <- Guid.NewGuid().ToString()
                locker.Status <- LockerStatus.Active
                locker.UseSimulation <- true
                locker.CreatedAt <- DateTime.Now
                do! lockerRepository.AddLockerAsync(locker)
                this.TempData.["Message"] <- box "Packstation erfolgreich erstellt."
                return this.RedirectToAction("Lockers") :> IActionResult
        }

    [<HttpGet>]
    member this.LockerDetails(id: string) : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! locker = lockerRepository.GetLockerByIdAsync(id)

                match locker with
                | None -> return this.NotFound() :> IActionResult
                | Some l ->
                    let! compartments = lockerRepository.GetCompartmentsByLockerAsync(id)
                    this.ViewData.["Compartments"] <- box compartments
                    return this.View(l) :> IActionResult
        }

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.AddCompartments(lockerId: string, count: int) : Task<IActionResult> =
        task {
            if not (this.RequireLogin()) then
                return this.RedirectToAction("Login", "User") :> IActionResult
            else
                let! existing = lockerRepository.GetCompartmentsByLockerAsync(lockerId)

                let startNumber =
                    if existing.Count = 0 then
                        1
                    else
                        (existing |> Seq.map (fun c -> c.CompartmentNumber) |> Seq.max) + 1

                for i in startNumber .. (startNumber + count - 1) do
                    let compartment = Compartment()
                    compartment.CompartmentId <- Guid.NewGuid().ToString()
                    compartment.LockerId <- lockerId
                    compartment.CompartmentNumber <- i
                    compartment.Status <- CompartmentStatus.Free
                    do! lockerRepository.AddCompartmentAsync(compartment)

                this.TempData.["Message"] <- box $"{count} Fächer hinzugefügt."

                let routeValues = RouteValueDictionary()
                routeValues.["id"] <- lockerId
                return this.RedirectToAction("LockerDetails", routeValues) :> IActionResult
        }

    /// Owner-only: form for creating an Admin account with a temporary password.
    [<HttpGet>]
    member this.CreateAdmin() : IActionResult =
        this.View(CreateAdminViewModel()) :> IActionResult

    /// Owner-only: creates an Admin account. The Admin is activated immediately
    /// but must change the temporary password on the first login.
    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.CreateAdmin(model: CreateAdminViewModel) : Task<IActionResult> =
        task {
            let email = if isNull model.UserEmail then "" else model.UserEmail

            if model.TemporaryPassword <> model.ConfirmPassword then
                this.ModelState.AddModelError("ConfirmPassword", "Die Passwörter stimmen nicht überein.")

            let! existing = userRepository.FindAccountByEmailAsync(email)

            if existing.IsSome then
                this.ModelState.AddModelError("UserEmail", "Diese E-Mail ist bereits registriert.")

            if not this.ModelState.IsValid then
                return this.View(model) :> IActionResult
            else
                let account = UserAccount()
                account.UserId <- Guid.NewGuid().ToString()
                account.UserName <- model.UserName
                account.UserEmail <- email
                account.UserPassword <- model.TemporaryPassword
                account.Certificate <- String.Empty
                account.Role <- UserRoleType.Admin
                account.IsActivated <- true
                account.IsRestricted <- false
                account.MustChangePassword <- true

                do! userRepository.AddNewAccountAsync(account)

                this.TempData.["Message"] <-
                    box $"Admin-Konto für {model.UserName} ({email}) wurde erstellt. Temporäres Passwort: {model.TemporaryPassword}. Bitte geben Sie diese Zugangsdaten an den Admin weiter. Er muss das Passwort bei der ersten Anmeldung ändern."

                return this.RedirectToAction("Users") :> IActionResult
        }

    /// Owner-only: deletes a user account. The Owner account itself is protected.
    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.DeleteUser(userId: string) : Task<IActionResult> =
        task {
            if String.IsNullOrEmpty(userId) then
                this.TempData.["Error"] <- box "Ungültiger Benutzer."
            elif userId = this.CurrentUserId() then
                this.TempData.["Error"] <- box "Sie können Ihr eigenes Konto nicht löschen."
            else
                let! target = userRepository.FindAccountByUserId(userId)

                match target with
                | Some acc when acc.Role = UserRoleType.Owner ->
                    this.TempData.["Error"] <- box "Der Owner-Account kann nicht gelöscht werden."
                | _ ->
                    do! userRepository.DeleteAccountAsync(userId)
                    this.TempData.["Message"] <- box "Benutzer wurde erfolgreich gelöscht."

            return this.RedirectToAction("Users") :> IActionResult
        }
