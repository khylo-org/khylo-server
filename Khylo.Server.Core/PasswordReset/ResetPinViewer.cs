using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Khylo.Server.Implementations.Users;

namespace Khylo.Server.Core.PasswordReset;

/// <summary>
/// Shows the one-time PIN that "Reset it on the server itself" wrote into Khylo's data folder, to someone at the server.
/// That folder is open only to administrators (it also holds the library, the users and IPTV logins), and on Windows even an
/// administrator's File Explorer can't open it without asking, so this asks Windows to run it as an administrator. The Start
/// menu has an entry for it: Khylo, Show password reset PIN.
/// </summary>
public static class ResetPinViewer
{
    /// <summary>
    /// The first argument that runs this instead of the server.
    /// </summary>
    public const string Argument = "--show-reset-pin";

    /// <summary>
    /// Shows the PINs waiting in the folder given after <c>--datadir</c> (Khylo's usual one on Windows when none is given),
    /// then waits for Enter when someone is looking.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <returns>The exit code.</returns>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var folder = ValueAfter(args, "--datadir") ?? DefaultFolder();
        if (string.IsNullOrWhiteSpace(folder))
        {
            Show("Say where Khylo keeps its data: --datadir followed by the folder.");
            return 2;
        }

        string text;
        try
        {
            text = Describe(ReadWaiting(folder), DateTime.UtcNow, TimeZoneInfo.Local);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
        {
            return RunAsAdministrator(args);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = $"Couldn't open Khylo's data folder ({folder}). {ex.Message}";
        }

        Show(text);
        return 0;
    }

    /// <summary>
    /// Reads every PIN file in the folder.
    /// </summary>
    /// <param name="folder">Khylo's data folder.</param>
    /// <returns>The files' contents.</returns>
    public static IReadOnlyList<string> ReadWaiting(string folder)
        => Directory.EnumerateFiles(folder, PasswordResetPin.FilePrefix + "*.json").Select(File.ReadAllText).ToList();

    /// <summary>
    /// Says which PINs are waiting and for whom, leaving out expired ones and files that aren't PIN files.
    /// </summary>
    /// <param name="files">The PIN files' contents.</param>
    /// <param name="nowUtc">The time now.</param>
    /// <param name="zone">The time zone to show the times in.</param>
    /// <returns>The text to show.</returns>
    public static string Describe(IEnumerable<string> files, DateTime nowUtc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(zone);

        var waiting = new List<(string User, string Pin, DateTime Until)>();
        foreach (var json in files)
        {
            if (Read(json) is { } reset && reset.Until > nowUtc)
            {
                waiting.Add(reset);
            }
        }

        if (waiting.Count == 0)
        {
            return "No password reset is waiting." + Environment.NewLine + Environment.NewLine
                + "On the Khylo sign-in page choose Forgot password, type the user name, choose Reset it on the server itself," + Environment.NewLine
                + "then open this again. A PIN lasts 30 minutes.";
        }

        var text = new StringBuilder("Khylo password reset").AppendLine().AppendLine();
        foreach (var (user, pin, until) in waiting.OrderBy(w => w.Until))
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(until, zone).ToString("t", CultureInfo.CurrentCulture);
            text.Append("  ").Append(user).Append(":  PIN ").Append(pin).Append("  (works until ").Append(local).Append(')').AppendLine();
        }

        return text.AppendLine()
            .Append("Type the PIN on the Khylo page that asked for it, then choose a new password. Each PIN works once.")
            .ToString();
    }

    /// <summary>
    /// Joins arguments into one Windows command line, quoting them so each arrives as it was.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The command line.</returns>
    public static string JoinArguments(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return string.Join(' ', args.Select(Quote));
    }

    private static (string User, string Pin, DateTime Until)? Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var user = root.GetProperty("UserName").GetString();
            var pin = root.GetProperty("Pin").GetString();
            var until = root.GetProperty("ExpirationDate").GetDateTime().ToUniversalTime();
            return string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pin) ? null : (user, pin, until);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Not a PIN file this can read: left out
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int RunAsAdministrator(string[] args)
    {
        var self = Environment.ProcessPath;
        if (string.IsNullOrEmpty(self))
        {
            Show("Only an administrator of this PC can see the PIN. Right-click this and choose Run as administrator.");
            return 1;
        }

        try
        {
            // A new window opens as the administrator once Windows asks and gets a Yes
            using var process = Process.Start(new ProcessStartInfo(self, JoinArguments(args)) { UseShellExecute = true, Verb = "runas" });
            return 0;
        }
        catch (Win32Exception)
        {
            Show("Only an administrator of this PC can see the PIN, and Windows didn't get the go-ahead." + Environment.NewLine
                + "Open this again and choose Yes, or sign in to Windows as an administrator.");
            return 1;
        }
    }

    private static void Show(string text)
    {
        Console.WriteLine();
        Console.WriteLine(text);
        if (Environment.UserInteractive && !Console.IsInputRedirected)
        {
            Console.WriteLine();
            Console.WriteLine("Press Enter to close.");
            Console.ReadLine();
        }
    }

    private static string? ValueAfter(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private static string? DefaultFolder()
        => OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Khylo", "data")
            : null;

    // Windows splits a command line back into arguments with these rules: backslashes only matter before a quote
    private static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return arg;
        }

        var quoted = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }

            quoted.Append('\\', c == '"' ? (slashes * 2) + 1 : slashes).Append(c);
            slashes = 0;
        }

        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }
}
