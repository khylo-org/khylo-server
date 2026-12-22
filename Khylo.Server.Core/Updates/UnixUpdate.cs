using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace Khylo.Server.Core.Updates;

/// <summary>
/// The Linux (including the Proxmox container) and Mac side of putting a new version in. Khylo runs there as a limited account,
/// so, like a limited Windows install, it only downloads and checks the update and leaves it in its stage folder. A helper the
/// package set up, running as root every minute or two (<c>khylo --apply-update</c>: a systemd timer on Linux, a launchd daemon
/// on a Mac), checks everything again on its own copies and then starts the script below, in its own unit, which backs up the
/// current version, installs the new one the way it was installed in the first place (the .deb with apt, the .tar.gz or the Mac
/// download with its install.sh), checks that Khylo answers, and puts the old version back if it doesn't.
/// </summary>
internal static class UnixUpdate
{
    /// <summary>The systemd timer the Linux package installs; its unit file being there means the helper is set up.</summary>
    internal const string TimerName = "khylo-update.timer";

    /// <summary>The launchd daemon the Mac install sets up for the helper.</summary>
    internal const string MacHelperPlist = "/Library/LaunchDaemons/org.khylo.update.plist";

    /// <summary>The launchd daemon that runs Khylo itself on a Mac.</summary>
    internal const string MacServerPlist = "/Library/LaunchDaemons/org.khylo.server.plist";

    // dpkg keeps a list of every installed package's files here; it exists only when Khylo was installed from the .deb
    private const string DebPackageList = "/var/lib/dpkg/info/khylo-server.list";

    // Runs as root in its own systemd unit (so stopping Khylo, or the helper ending, doesn't stop it): back up, install, check
    // Khylo answers, or put the old version back. Every value put in below has been checked (build number, checksum, port) or was
    // made by the helper (folders, file names), and none can hold a quote.
    private const string LinuxScript = """
        #!/bin/sh
        WORK='{{WORK}}'
        PKG='{{PACKAGE}}'
        SHA='{{SHA256}}'
        BUILD='{{BUILD}}'
        PORT='{{PORT}}'
        KIND='{{KIND}}'
        LOG="$WORK/update.log"
        RESULT="$WORK/result.txt"
        BACKUP="$WORK/previous"
        log() { echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $*" >> "$LOG"; }
        finish() {
            rm -f "$PKG"
            rm -rf "$WORK/unpacked"
            systemctl start khylo >/dev/null 2>&1 || true
            systemctl start khylo-update.timer >/dev/null 2>&1 || true
        }
        trap finish EXIT
        healthy() {
            i=0
            while [ "$i" -lt 36 ]; do
                sleep 5
                if command -v curl >/dev/null 2>&1; then
                    curl -fsS --max-time 5 "http://127.0.0.1:$PORT/health" 2>/dev/null | grep -q Healthy && return 0
                elif command -v wget >/dev/null 2>&1; then
                    wget -qO- -T 5 "http://127.0.0.1:$PORT/health" 2>/dev/null | grep -q Healthy && return 0
                elif [ "$i" -ge 6 ] && systemctl is-active --quiet khylo; then
                    return 0
                fi
                i=$((i + 1))
            done
            return 1
        }
        log "Update to $BUILD started"
        actual=$(sha256sum "$PKG" | cut -d' ' -f1)
        if [ "$actual" != "$SHA" ]; then
            log "The package changed after Khylo checked it, so it was not installed"
            echo "failed|$BUILD" > "$RESULT"
            exit 1
        fi
        systemctl stop khylo-update.timer >/dev/null 2>&1 || true
        systemctl stop khylo >/dev/null 2>&1 || true
        rm -rf "$BACKUP"
        mkdir -p "$BACKUP"
        if ! cp -a /opt/khylo "$BACKUP/opt-khylo" || ! cp -a /usr/lib/khylo "$BACKUP/usr-lib-khylo"; then
            log "Couldn't back up the current version, so nothing was changed"
            rm -rf "$BACKUP"
            echo "failed|$BUILD" > "$RESULT"
            exit 1
        fi
        log "Backed up the current version"
        if [ "$KIND" = deb ]; then
            # The owner's edited settings file is kept, and no question can stop the install
            DEBIAN_FRONTEND=noninteractive timeout 900 apt-get install -y -q \
                -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold "$PKG" >> "$LOG" 2>&1
            code=$?
        else
            mkdir -p "$WORK/unpacked" && tar -xzf "$PKG" -C "$WORK/unpacked" && \
                timeout 900 sh "$(ls -d "$WORK"/unpacked/khylo-server-*/ | head -n 1)install.sh" >> "$LOG" 2>&1
            code=$?
        fi
        log "The installer finished with $code"
        systemctl start khylo >/dev/null 2>&1 || true
        # A failed install counts as failed even if the old version still answers
        if [ "$code" -eq 0 ] && healthy; then
            log "The new version is answering"
            echo "ok|$BUILD" > "$RESULT"
            rm -rf "$BACKUP"
            log "Removed the backup of the old version"
        else
            log "The new version did not start; putting the old one back"
            systemctl stop khylo >/dev/null 2>&1 || true
            rm -rf /opt/khylo /usr/lib/khylo
            cp -a "$BACKUP/opt-khylo" /opt/khylo
            cp -a "$BACKUP/usr-lib-khylo" /usr/lib/khylo
            systemctl daemon-reload >/dev/null 2>&1 || true
            systemctl start khylo >/dev/null 2>&1 || true
            echo "rolledback|$BUILD" > "$RESULT"
        fi
        """;

    // The same on a Mac, where launchd runs Khylo as the owner and the download's install.sh puts it in and starts it
    private const string MacScript = """
        #!/bin/bash
        WORK='{{WORK}}'
        PKG='{{PACKAGE}}'
        SHA='{{SHA256}}'
        BUILD='{{BUILD}}'
        PORT='{{PORT}}'
        OWNER='{{OWNER}}'
        INSTALL=/usr/local/khylo
        LABEL=org.khylo.server
        PLIST=/Library/LaunchDaemons/org.khylo.server.plist
        LOG="$WORK/update.log"
        RESULT="$WORK/result.txt"
        BACKUP="$WORK/previous"
        log() { echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $*" >> "$LOG"; }
        finish() {
            rm -f "$PKG"
            rm -rf "$WORK/unpacked"
            launchctl print "system/$LABEL" >/dev/null 2>&1 || launchctl bootstrap system "$PLIST" >/dev/null 2>&1 || true
        }
        trap finish EXIT
        healthy() {
            for _ in $(seq 1 36); do
                sleep 5
                curl -fsS --max-time 5 "http://127.0.0.1:$PORT/health" 2>/dev/null | grep -q Healthy && return 0
            done
            return 1
        }
        log "Update to $BUILD started"
        actual=$(shasum -a 256 "$PKG" | cut -d' ' -f1)
        if [ "$actual" != "$SHA" ]; then
            log "The package changed after Khylo checked it, so it was not installed"
            echo "failed|$BUILD" > "$RESULT"
            exit 1
        fi
        rm -rf "$BACKUP"
        mkdir -p "$BACKUP"
        if ! cp -a "$INSTALL" "$BACKUP/khylo"; then
            log "Couldn't back up the current version, so nothing was changed"
            rm -rf "$BACKUP"
            echo "failed|$BUILD" > "$RESULT"
            exit 1
        fi
        log "Backed up the current version"
        mkdir -p "$WORK/unpacked" && tar -xzf "$PKG" -C "$WORK/unpacked"
        dir=$(ls -d "$WORK"/unpacked/khylo-server-*/ | head -n 1)
        # install.sh stops Khylo, puts the new one in and starts it again, for the account Khylo runs as
        SUDO_USER="$OWNER" bash "${dir}install.sh" >> "$LOG" 2>&1
        code=$?
        log "The installer finished with $code"
        # A failed install counts as failed even if the old version still answers
        if [ "$code" -eq 0 ] && healthy; then
            log "The new version is answering"
            echo "ok|$BUILD" > "$RESULT"
            rm -rf "$BACKUP"
            log "Removed the backup of the old version"
        else
            log "The new version did not start; putting the old one back"
            launchctl bootout "system/$LABEL" >/dev/null 2>&1 || true
            sleep 2
            rsync -a --delete "$BACKUP/khylo/" "$INSTALL/"
            launchctl bootstrap system "$PLIST" >/dev/null 2>&1 || true
            echo "rolledback|$BUILD" > "$RESULT"
        fi
        """;

    /// <summary>How Khylo was installed here, which decides what an update is made of.</summary>
    internal enum Kind
    {
        /// <summary>Not an install that can update itself (Windows has its own way, Docker can't).</summary>
        None,

        /// <summary>Linux from the .deb (Debian, Ubuntu, and the Proxmox container).</summary>
        Deb,

        /// <summary>Linux from the .tar.gz and its install.sh.</summary>
        Tarball,

        /// <summary>A Mac, from its download and install.sh.</summary>
        Mac
    }

    // A Mac account name as macOS allows them; anything else isn't put in the script
    private static Regex AccountName { get; } = new("^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);

    private static Regex PlistUserName { get; } = new("<key>UserName</key>\\s*<string>([^<]*)</string>", RegexOptions.CultureInvariant);

    // How this copy of Khylo was installed
    internal static Kind HowInstalled()
    {
        if (OperatingSystem.IsMacOS())
        {
            return Kind.Mac;
        }

        if (!OperatingSystem.IsLinux() || InContainer())
        {
            return Kind.None;
        }

        return File.Exists(DebPackageList) ? Kind.Deb : Kind.Tarball;
    }

    // Docker: a container can't replace its own image
    internal static bool InContainer() => File.Exists("/.dockerenv") || Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";

    // Whether the package set up the helper that installs updates (its files are root's, so Khylo's own account can't fake them)
    internal static bool HelperInstalled(Kind kind) => kind switch
    {
        Kind.Deb or Kind.Tarball => File.Exists(Path.Combine("/usr/lib/systemd/system", TimerName)) || File.Exists(Path.Combine("/etc/systemd/system", TimerName)),
        Kind.Mac => File.Exists(MacHelperPlist),
        _ => false
    };

    // Whether this install can update itself, and if not, what to tell the owner. Kept apart from the checks above so it can be tested anywhere.
    internal static (bool Can, string? Why) Decide(bool docker, bool realBuild, Kind kind, bool helperInstalled)
    {
        if (docker)
        {
            return (false, "Khylo is running in Docker, and a container can't replace its own image. Where you run Docker, run \"docker compose pull\" and then \"docker compose up -d\" (on a NAS, use its pull and recreate buttons). If you installed from a downloaded Docker file, load the new file with \"docker load -i\" and run \"docker compose up -d\". Your library and settings stay as they are.");
        }

        if (!realBuild)
        {
            return (false, "This is a development copy of Khylo, so it doesn't update itself.");
        }

        if (kind == Kind.None)
        {
            return (false, "On this kind of install Khylo doesn't update itself. Download the new version from the release page and install it the way you did before.");
        }

        if (!helperInstalled)
        {
            return (false, "This Khylo was installed before it could update itself. Install the new version once from the release page, the way you installed Khylo; after that it updates itself.");
        }

        return (true, null);
    }

    // The release file this kind of install updates from
    internal static string AssetName(Kind kind, string version, Architecture architecture)
    {
        var arm = architecture == Architecture.Arm64;
        return kind switch
        {
            Kind.Deb => $"khylo-server_{version}_{(arm ? "arm64" : "amd64")}.deb",
            Kind.Tarball => $"khylo-server-{version}-linux-{(arm ? "arm64" : "amd64")}.tar.gz",
            Kind.Mac => $"khylo-server-{version}-macos-{(arm ? "arm64" : "x64")}.tar.gz",
            _ => throw new InvalidOperationException("This kind of install doesn't update itself.")
        };
    }

    // Where root keeps what an update needs (its copies, the script, the backup). Its parent only root may write to, so no other
    // account can make this folder, or put a link in its place.
    internal static string PrivateRoot() => OperatingSystem.IsMacOS() ? "/Library/Application Support/KhyloUpdate" : "/var/lib/khylo-update";

    // The account Khylo runs as on a Mac, from its launchd daemon (root's file), if it is a plain account name
    internal static string? MacOwner(string plistText)
    {
        var match = PlistUserName.Match(plistText);
        var name = match.Success ? match.Groups[1].Value : null;
        return name is not null && AccountName.IsMatch(name) && !string.Equals(name, "root", StringComparison.Ordinal) ? name : null;
    }

    // The script for this update, with its values put in; the values are checked here once more, so the script can't be steered
    internal static string Script(Kind kind, string work, string package, string sha256, string build, int port, string? owner)
    {
        if (!KhyloReleaseFeed.IsValidTag(build))
        {
            throw new InvalidOperationException("The update has no valid build number.");
        }

        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit) || port is < 1 or > 65535)
        {
            throw new InvalidOperationException("The update's checksum or port isn't valid.");
        }

        foreach (var path in new[] { work, package })
        {
            if (path.Contains('\'', StringComparison.Ordinal) || path.Contains('\n', StringComparison.Ordinal) || !Path.IsPathRooted(path))
            {
                throw new InvalidOperationException("An update path isn't usable.");
            }
        }

        string template;
        if (kind == Kind.Mac)
        {
            if (owner is null || !AccountName.IsMatch(owner))
            {
                throw new InvalidOperationException("The account Khylo runs as on this Mac wasn't found.");
            }

            template = MacScript.Replace("{{OWNER}}", owner, StringComparison.Ordinal);
        }
        else if (kind is Kind.Deb or Kind.Tarball)
        {
            template = LinuxScript.Replace("{{KIND}}", kind == Kind.Deb ? "deb" : "tarball", StringComparison.Ordinal);
        }
        else
        {
            throw new InvalidOperationException("This kind of install doesn't update itself.");
        }

        return template
            .Replace("{{WORK}}", work, StringComparison.Ordinal)
            .Replace("{{PACKAGE}}", package, StringComparison.Ordinal)
            .Replace("{{SHA256}}", sha256, StringComparison.Ordinal)
            .Replace("{{BUILD}}", build, StringComparison.Ordinal)
            .Replace("{{PORT}}", port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .ReplaceLineEndings("\n") + "\n";
    }

    // A new folder for each update, only root may open it, under a root that isn't a link
    [UnsupportedOSPlatform("windows")]
    internal static string CreatePrivateWorkFolder(string root)
    {
        const UnixFileMode RootOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var info = new DirectoryInfo(root);
        if (info.Exists && (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw new InvalidOperationException("The update folder is a link, so Khylo won't use it.");
        }

        Directory.CreateDirectory(root, RootOnly);
        File.SetUnixFileMode(root, RootOnly);

        foreach (var old in Directory.EnumerateDirectories(root, "run-*"))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(old) > TimeSpan.FromDays(1))
                {
                    Directory.Delete(old, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the next time
            }
        }

        var folder = Path.Combine(root, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder, RootOnly);
        return folder;
    }

    // Starts the script where it outlives the helper: on Linux in a unit of its own (the helper's unit, and anything left in it,
    // ends when the helper does); on a Mac the helper's daemon leaves what it started running (AbandonProcessGroup)
    [UnsupportedOSPlatform("windows")]
    internal static void StartScript(string script, string work)
    {
        var shell = OperatingSystem.IsMacOS() ? "/bin/bash" : "/bin/sh";
        ProcessStartInfo info;
        var systemdRun = new[] { "/usr/bin/systemd-run", "/bin/systemd-run" }.FirstOrDefault(File.Exists);
        if (OperatingSystem.IsLinux() && systemdRun is not null)
        {
            info = new ProcessStartInfo(systemdRun) { UseShellExecute = false };
            foreach (var argument in new[] { "--collect", "--quiet", "--unit", "khylo-update-run-" + Path.GetFileName(work)[4..16], shell, script })
            {
                info.ArgumentList.Add(argument);
            }

            using var started = Process.Start(info) ?? throw new InvalidOperationException("systemd wouldn't start the update.");
            started.WaitForExit(30_000);
            if (started.ExitCode != 0)
            {
                throw new InvalidOperationException("systemd wouldn't start the update.");
            }

            return;
        }

        info = new ProcessStartInfo(shell) { UseShellExecute = false };
        info.ArgumentList.Add(script);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("The update couldn't be started.");
    }
}
