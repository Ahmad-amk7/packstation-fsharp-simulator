namespace PackstationFsharp.Controllers

open System
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Mvc
open Microsoft.AspNetCore.Mvc.Filters
open Microsoft.AspNetCore.Routing
open PackstationFsharp.Models

/// Global MVC filter that enforces the role model:
///   * Owner  - the first account; full access, including user management.
///   * Admin  - created by the Owner; back-office access, must change the
///              temporary password on first login.
///   * Customer (User/Sender/Recipient/Employee) - may only send, track and
///              receive parcels; no access to the admin/employee dashboards.
type AccessControlFilter() =

    static member private Redirect(action: string, controller: string) : IActionResult =
        RedirectToActionResult(action, controller, RouteValueDictionary()) :> IActionResult

    static member private RouteValue(context: ActionExecutingContext, key: string) : string =
        let mutable value: obj = null
        if context.RouteData.Values.TryGetValue(key, &value) && not (isNull value) then
            value.ToString()
        else
            ""

    interface IActionFilter with
        member _.OnActionExecuting(context: ActionExecutingContext) =
            let session = context.HttpContext.Session
            let userId = session.GetString("UserId")
            let roleText = session.GetString("UserRole")
            let loggedIn = not (String.IsNullOrEmpty(userId))

            let controller = AccessControlFilter.RouteValue(context, "controller")
            let action = AccessControlFilter.RouteValue(context, "action")

            let role =
                match Int32.TryParse(roleText) with
                | true, value -> enum<UserRoleType> value
                | _ -> UserRoleType.User

            let isStaff = role = UserRoleType.Admin || role = UserRoleType.Owner
            let isOwner = role = UserRoleType.Owner
            let mustChangePassword = loggedIn && session.GetString("MustChangePassword") = "1"

            // While a forced password change is pending, only the change form
            // (and logout) may be used.
            let isPasswordChangeAction =
                controller = "User" && (action = "ChangePassword" || action = "Logout")

            // Only the Owner may manage accounts / create Admins.
            let isOwnerOnlyAction =
                controller = "Admin"
                && (action = "Users" || action = "CreateAdmin" || action = "DeleteUser")

            if mustChangePassword && not isPasswordChangeAction then
                context.Result <- AccessControlFilter.Redirect("ChangePassword", "User")
            elif (controller = "Admin" || controller = "Employee") && not loggedIn then
                context.Result <- AccessControlFilter.Redirect("Login", "User")
            elif (controller = "Admin" || controller = "Employee") && not isStaff then
                context.Result <- AccessControlFilter.Redirect("AccessDenied", "Home")
            elif isOwnerOnlyAction && not isOwner then
                context.Result <- AccessControlFilter.Redirect("AccessDenied", "Home")

        member _.OnActionExecuted(_context: ActionExecutedContext) = ()
