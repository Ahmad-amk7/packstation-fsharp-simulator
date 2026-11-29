namespace PackstationFsharp.Controllers

open System
open System.Diagnostics
open System.Threading.Tasks
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Mvc
open PackstationFsharp.Models
open PackstationFsharp.Repositories
open Renci.SshNet

type LockerController(
    parcelRepository: IParcelRepository,
    lockerRepository: ILockerRepository,
    servoControl: ServoControl
) =
    inherit Controller()

    member private this.CurrentUserId() =
        this.HttpContext.Session.GetString("UserId") |> Option.ofObj |> Option.defaultValue ""

    member private this.TempString(key: string) =
        // TempData round-trips values through serialization. GUID-like or numeric
        // strings can come back as Guid/int, so convert instead of casting.
        match this.TempData.[key] with
        | null -> ""
        | value -> Convert.ToString(value)

    member private this.RemoteIpAddress() =
        match this.HttpContext.Connection.RemoteIpAddress with
        | null -> null
        | ip -> ip.ToString()

    /// Resolves the Raspberry Pi servo channel (0-15) for a compartment.
    member private this.ServoChannelFor(compartmentId: string, parcelCompartmentId: string) : Task<int> =
        task {
            let id =
                if String.IsNullOrEmpty(compartmentId) then parcelCompartmentId else compartmentId

            if String.IsNullOrEmpty(id) then
                return 0
            else
                let! compartment = lockerRepository.GetCompartmentByIdAsync(id)

                match compartment with
                | Some c -> return c.ServoChannel
                | None -> return 0
        }

    [<HttpGet>]
    member this.Open() : IActionResult =
        this.View() :> IActionResult

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.Open(code: string) : Task<IActionResult> =
        task {
            if String.IsNullOrEmpty(code) || code.Length <> 6 then
                this.TempData.["Error"] <- box "Bitte geben Sie einen gültigen 6-stelligen Code ein."
                return this.View() :> IActionResult
            else
                let! pickupCode = parcelRepository.GetValidCodeAsync(code)

                match pickupCode with
                | None ->
                    this.TempData.["Error"] <- box "Ungültiger oder abgelaufener Code."
                    return this.View() :> IActionResult
                | Some pc ->
                    let! parcel = parcelRepository.GetParcelByIdAsync(pc.ParcelId)

                    match parcel with
                    | None ->
                        this.TempData.["Error"] <- box "Paket nicht gefunden."
                        return this.View() :> IActionResult
                    | Some p ->
                        let! compartment = lockerRepository.GetCompartmentByIdAsync(pc.CompartmentId)

                        match compartment with
                        | Some c -> this.ViewData.["Compartment"] <- box c
                        | None -> ()

                        this.ViewData.["Parcel"] <- box p
                        this.ViewData.["PickupCode"] <- box pc
                        this.ViewData.["CompartmentId"] <- box pc.CompartmentId
                        this.TempData.["OpenCode"] <- box code
                        this.TempData.["CompartmentId"] <- box pc.CompartmentId
                        return this.View("OpenConfirm") :> IActionResult
        }

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.Unlock1() : Task<IActionResult> =
        task {
            let code = this.TempString("OpenCode")
            let compId = this.TempString("CompartmentId")

            let! pickupCode = parcelRepository.GetValidCodeAsync(code)

            match pickupCode with
            | None ->
                this.TempData.["Error"] <- box "Ungültiger Code."
                return this.RedirectToAction("Open") :> IActionResult
            | Some pc ->
                let! parcel = parcelRepository.GetParcelByIdAsync(pc.ParcelId)

                match parcel with
                | None -> return this.RedirectToAction("Open") :> IActionResult
                | Some p ->
                    let! servoChannel = this.ServoChannelFor(compId, p.CompartmentId)

                    // Open the compartment that belongs to this pickup code
                    servoControl.OpenServo(servoChannel)

                    let log = PickupLog()
                    log.LogId <- Guid.NewGuid().ToString()
                    log.ParcelId <- p.ParcelId
                    log.CompartmentId <- compId
                    log.UserId <- this.CurrentUserId()
                    log.Action <- "Open"
                    log.ActionAt <- DateTime.Now
                    log.IpAddress <- this.RemoteIpAddress()
                    log.Details <- $"Fach geöffnet (Servo {servoChannel})"
                    do! parcelRepository.AddPickupLogAsync(log)

                    this.ViewData.["Parcel"] <- box p
                    this.ViewData.["CompartmentId"] <- box compId
                    this.TempData.["ParcelIdForPickup"] <- box p.ParcelId
                    this.TempData.["CompIdForPickup"] <- box compId
                    this.TempData.["CodeIdForPickup"] <- box pc.CodeId
                    return this.View("Unlock") :> IActionResult
        }

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.ConfirmReceived() : Task<IActionResult> =
        task {
            let parcelId = this.TempString("ParcelIdForPickup")
            let compId = this.TempString("CompIdForPickup")
            let codeId = this.TempString("CodeIdForPickup")


            let! parcel = parcelRepository.GetParcelByIdAsync(parcelId)

            match parcel with
            | Some p ->
                let! servoChannel = this.ServoChannelFor(compId, p.CompartmentId)

                // Close the compartment door (same servo that was opened)
                servoControl.CloseServo(servoChannel)

                p.Status <- ParcelStatus.PickedUp
                p.PickedUpAt <- Nullable(DateTime.Now)
                do! parcelRepository.UpdateParcelAsync(p)
                do! lockerRepository.UpdateCompartmentStatusAsync(compId, CompartmentStatus.Free, null)
                do! parcelRepository.MarkCodeUsedAsync(codeId)

                let log = PickupLog()
                log.LogId <- Guid.NewGuid().ToString()
                log.ParcelId <- p.ParcelId
                log.CompartmentId <- compId
                log.UserId <- this.CurrentUserId()
                log.Action <- "PickedUp"
                log.ActionAt <- DateTime.Now
                log.IpAddress <- this.RemoteIpAddress()
                log.Details <- "Paket entnommen - Fach freigegeben"
                do! parcelRepository.AddPickupLogAsync(log)
            | None -> ()

            this.TempData.["Message"] <-
                box "Vielen Dank! Das Paket wurde als abgeholt markiert. Das Fach wird geschlossen."

            return this.RedirectToAction("Open") :> IActionResult
        }

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.AutoClose() : Task<IActionResult> =
        task {
            let parcelId = this.TempString("ParcelIdForPickup")
            let compId = this.TempString("CompIdForPickup")

            let! parcel = parcelRepository.GetParcelByIdAsync(parcelId)

            match parcel with
            | Some p ->
                let! servoChannel = this.ServoChannelFor(compId, p.CompartmentId)

                // Close the compartment door (same servo that was opened)
                servoControl.CloseServo(servoChannel)

                let log = PickupLog()
                log.LogId <- Guid.NewGuid().ToString()
                log.ParcelId <- p.ParcelId
                log.CompartmentId <- compId
                log.UserId <- this.CurrentUserId()
                log.Action <- "AutoClose"
                log.ActionAt <- DateTime.Now
                log.IpAddress <- this.RemoteIpAddress()
                log.Details <- "Automatisches Schließen (Timeout)"
                do! parcelRepository.AddPickupLogAsync(log)
            | None -> ()

            this.TempData.["Message"] <- box "Das Fach wurde automatisch geschlossen."
            return this.RedirectToAction("Open") :> IActionResult
        }

    [<HttpPost>]
    [<ValidateAntiForgeryToken>]
    member this.Unlock() : Task<IActionResult> =
        task {
            // ملاحظة: TempData تُحذف بعد القراءة، لذا نقوم بتخزينها بمتغيرات محلية فوراً
            let code = this.TempString("OpenCode")
            let compId = this.TempString("CompartmentId")

            // إعادة تعيينهم في TempData إذا كنت تحتاجهم في الصفحات اللاحقة (مثل ConfirmReceived)
            this.TempData.["CompartmentId"] <- box compId
            this.TempData.["OpenCode"] <- box code

            let! pickupCode = parcelRepository.GetValidCodeAsync(code)

            match pickupCode with
            | None ->
                this.TempData.["Error"] <- box "Ungültiger Code."
                return this.RedirectToAction("Open") :> IActionResult
            | Some pc ->
                let! parcel = parcelRepository.GetParcelByIdAsync(pc.ParcelId)

                match parcel with
                | None -> return this.RedirectToAction("Open") :> IActionResult
                | Some p ->
                    let! servoChannel = this.ServoChannelFor(compId, p.CompartmentId)

                    // Open exactly the compartment of this pickup code:
                    // python3 all_servos_test.py <servo 0-15>
                    servoControl.OpenServo(servoChannel)

                    let compartmentIdForDisplay =
                        if String.IsNullOrEmpty(compId) then
                            (if isNull p.CompartmentId then "" else p.CompartmentId)
                        else
                            compId

                    if not (String.IsNullOrEmpty(compartmentIdForDisplay)) then
                        let! compartment = lockerRepository.GetCompartmentByIdAsync(compartmentIdForDisplay)

                        match compartment with
                        | Some c -> this.ViewData.["Compartment"] <- box c
                        | None -> ()

                    let log = PickupLog()
                    log.LogId <- Guid.NewGuid().ToString()
                    log.ParcelId <- p.ParcelId
                    log.CompartmentId <- compId
                    log.UserId <- this.CurrentUserId()
                    log.Action <- "Open"
                    log.ActionAt <- DateTime.Now
                    log.IpAddress <- this.RemoteIpAddress()
                    log.Details <- $"Fach geöffnet (Servo {servoChannel})"
                    do! parcelRepository.AddPickupLogAsync(log)

                    this.ViewData.["Parcel"] <- box p
                    this.ViewData.["CompartmentId"] <- box compId
                    this.TempData.["ParcelIdForPickup"] <- box p.ParcelId
                    this.TempData.["CompIdForPickup"] <- box compId
                    this.TempData.["CodeIdForPickup"] <- box pc.CodeId
                    return this.View("Unlock") :> IActionResult
        }
