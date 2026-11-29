namespace PackstationFsharp.Models

open System
open System.IO
open System.Security.Cryptography
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.Logging
open Renci.SshNet
open Renci.SshNet.Common

/// Controls the servo motors connected to the Raspberry Pi.
/// Each compartment is mapped to one servo channel (compartment N -> servo N-1).
type ServoControl(configuration: IConfiguration, logger: ILogger<ServoControl>) =

    let setting key = configuration.[key]

    let quoteShellArgument (value: string) =
        "'" + value.Replace("'", "'\\''") + "'"

    let run (channel: int) (action: string) =
        if channel < 0 || channel > 15 then
            invalidArg "channel" "Servo channel must be between 0 and 15."

        let host = setting "RaspberryPi:Host"
        let user = setting "RaspberryPi:User"
        let keyPath = setting "RaspberryPi:PrivateKeyPath"
        let expectedFingerprint = setting "RaspberryPi:HostKeyFingerprint"
        let pythonPath = setting "RaspberryPi:PythonPath"
        let scriptPath = setting "RaspberryPi:ScriptPath"

        if
            [ host; user; keyPath; expectedFingerprint; pythonPath; scriptPath ]
            |> List.exists String.IsNullOrWhiteSpace
        then
            logger.LogInformation("Raspberry Pi control is disabled because its SSH settings are incomplete.")
        else
            let normalizedFingerprint =
                let fingerprint = expectedFingerprint.Trim()

                if fingerprint.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase) then
                    fingerprint.Substring("SHA256:".Length).TrimEnd('=')
                else
                    fingerprint.TrimEnd('=')

            if normalizedFingerprint.Length <> 43 then
                invalidOp "RaspberryPi:HostKeyFingerprint must be a verified SHA-256 fingerprint."

            try
                use keyFile = new PrivateKeyFile(keyPath)
                let keySource: IPrivateKeySource = keyFile
                let authentication = new PrivateKeyAuthenticationMethod(user, [| keySource |])
                let port = configuration.GetValue<int>("RaspberryPi:Port", 22)
                let authenticationMethod: AuthenticationMethod = authentication
                let connectionInfo = new ConnectionInfo(host, port, user, [| authenticationMethod |])
                connectionInfo.Timeout <- TimeSpan.FromSeconds(8.0)

                use client = new SshClient(connectionInfo)

                client.HostKeyReceived.Add(fun eventArgs ->
                    let actualFingerprint =
                        SHA256.HashData(eventArgs.HostKey)
                        |> Convert.ToBase64String
                        |> fun fingerprint -> fingerprint.TrimEnd('=')

                    eventArgs.CanTrust <-
                        String.Equals(
                            actualFingerprint,
                            normalizedFingerprint,
                            StringComparison.OrdinalIgnoreCase
                        ))

                client.Connect()

                if not client.IsConnected then
                    invalidOp "SSH connection to the Raspberry Pi was not established."

                let command =
                    String.concat
                        " "
                        [ quoteShellArgument pythonPath
                          quoteShellArgument scriptPath
                          string channel
                          action ]

                let result = client.RunCommand(command)

                if result.ExitStatus.HasValue && result.ExitStatus.Value <> 0 then
                    logger.LogError(
                        "Raspberry Pi command failed with exit status {ExitStatus}: {Error}",
                        result.ExitStatus,
                        result.Error
                    )

                client.Disconnect()
            with
            | :? SshException as ex -> logger.LogError(ex, "Raspberry Pi SSH operation failed.")
            | :? IOException as ex -> logger.LogError(ex, "Raspberry Pi SSH key or connection could not be read.")
            | :? UnauthorizedAccessException as ex -> logger.LogError(ex, "Access to the Raspberry Pi SSH key was denied.")
            | :? CryptographicException as ex -> logger.LogError(ex, "The Raspberry Pi SSH key could not be loaded.")

    member _.OpenServo(channel: int) = run channel "open"

    member _.CloseServo(channel: int) = run channel "close"
