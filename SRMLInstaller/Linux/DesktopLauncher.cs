using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SRMLInstaller
{
    static class DesktopLauncher
    {
        public static bool TryStart(string[] args)
        {
            // Double-click launches have no terminal. Explicit command-line
            // invocations retain their normal redirection and scripting behavior.
            if (args.Length != 0 || !Console.IsInputRedirected || !IsOutputDiscarded() ||
                (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
                 string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))))
                return false;

            string executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable)) throw new IOException("Cannot locate the installer executable.");
            var terminals = new[]
            {
                new[] { "xdg-terminal-exec", "--" },
                new[] { "konsole", "--separate", "-e" },
                new[] { "ptyxis", "--new-window", "--" },
                new[] { "kgx", "--" },
                new[] { "gnome-terminal", "--" },
                new[] { "xfce4-terminal", "--disable-server", "-x" },
                new[] { "x-terminal-emulator", "-e" },
                new[] { "xterm", "-e" },
                new[] { "alacritty", "-e" },
                new[] { "kitty" },
                new[] { "foot" },
                new[] { "ghostty", "-e" },
                new[] { "wezterm", "start", "--" },
                new[] { "mate-terminal", "-x" }
            };
            foreach (var terminal in terminals)
            {
                // --console also prevents a terminal wrapper from recursively opening windows.
                if (TryRun(terminal, executable, "--console")) return true;
            }
            const string message = "No supported terminal was found. Open a terminal in this folder and run ./SRMLInstaller --console.";
            ShowError(message);
            throw new IOException(message);
        }

        static bool TryRun(string[] command, params string[] arguments)
        {
            try
            {
                using (var process = Process.Start(command[0], command.Skip(1).Concat(arguments)))
                {
                    // A wrapper such as xdg-terminal-exec starts even when no
                    // terminal is configured, then exits with an error.
                    return !process.WaitForExit(1500) || process.ExitCode == 0;
                }
            }
            catch (Win32Exception) { return false; }
        }

        // Desktop launches discard stderr, so a failure needs a visible message.
        static void ShowError(string message)
        {
            var notifiers = new[]
            {
                new[] { "zenity", "--error", "--title=SRML Installer", "--text=" + message },
                new[] { "kdialog", "--title", "SRML Installer", "--error", message },
                new[] { "notify-send", "--urgency=critical", "SRML Installer", message },
                new[] { "xmessage", message }
            };
            foreach (var notifier in notifiers)
                if (TryRun(notifier)) return;
        }

        // File managers and desktop launchers send output to /dev/null or the
        // session journal socket. Scripts redirect it to files or pipes.
        static bool IsOutputDiscarded()
        {
            try
            {
                var target = new FileInfo("/proc/self/fd/1").LinkTarget;
                return target == "/dev/null" || target != null && target.StartsWith("socket:", StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
