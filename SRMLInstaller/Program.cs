using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Mono.Cecil;

namespace SRMLInstaller
{
    class Program
    {
        public const String SRML = "SRML.dll";
        public const String embeddedResourcePath = "SRMLInstaller.Libs.";

        static int Main(string[] args)
        {
            bool noPause = Console.IsInputRedirected;
            try
            {
#if NET
                if (DesktopLauncher.TryStart(args)) return 0;
#endif
                bool uninstall = false;
                bool install = false;
                string gamePath = null;
                foreach (var arg in args)
                {
                    switch (arg)
                    {
                        case "--help": case "-h":
                            Console.WriteLine("Usage: SRMLInstaller [game-directory] [--install | --uninstall] [--no-pause]");
                            Console.WriteLine("Without a directory, searches beside the installer, the current directory, and Steam libraries.");
                            return 0;
                        case "--install": install = true; break;
                        case "--uninstall": uninstall = true; break;
                        case "--no-pause": noPause = true; break;
                        case "--console": break;
                        case "-v": case "-vi": install = true; noPause = true; break;
                        case "-vu": uninstall = true; noPause = true; break;
                        default:
                            if (arg.StartsWith("-") || gamePath != null) throw new ArgumentException($"Unexpected argument: {arg}");
                            gamePath = arg;
                            break;
                    }
                }
                if (install && uninstall) throw new ArgumentException("Choose either --install or --uninstall.");
                string filename = gamePath == null ? GameFinder.FindGame() : GameFinder.ResolveGame(gamePath);
                string managed = Path.GetDirectoryName(filename);
                string root = Directory.GetParent(managed).Parent.FullName;
                Console.WriteLine($"Game: {root}");
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(embeddedResourcePath + SRML))
                using (var loader = AssemblyDefinition.ReadAssembly(stream))
                using (var patcher = new Patcher(filename, loader.MainModule.GetType("SRML.Main").Methods.First(method => method.Name == "PreLoad")))
                {
                    bool patched = patcher.WasPatched;
                    if (patched && !install && !uninstall)
                    {
                        if (Console.IsInputRedirected) throw new ArgumentException("Game is already patched. Specify --install to update or --uninstall to remove SRML.");
                        while (true)
                        {
                            Console.Write("Game is already patched. Uninstall? [y/n, n updates]: ");
                            var answer = Console.ReadLine();
                            if (answer == null) throw new OperationCanceledException();
                            if (answer == "y" || answer == "yes") { uninstall = true; break; }
                            if (answer == "n" || answer == "no") break;
                        }
                    }
                    using (var resources = new ResourceChanges())
                    {
                        if (uninstall)
                        {
                            SendFilesOver(managed, root, resources, true);
                            if (patched) patcher.Uninstall();
                            else Console.WriteLine("Game is not patched.");
                        }
                        else
                        {
                            // Refresh the bootstrap as well as the libraries on updates.
                            patcher.Patch();
                            SendFilesOver(managed, root, resources, false);
                            patcher.Save();
                        }
                        resources.Commit();
                    }
                    if (uninstall) Console.WriteLine("Uninstallation complete. Mods and configuration have been kept.");
                    else
                    {
                        var mods = Path.Combine(root, "SRML", "Mods");
                        Directory.CreateDirectory(mods);
                        Console.WriteLine($"{(patched ? "Update" : "Installation")} complete! Mods: {mods}");
                    }
                }
                Pause(noPause);
                return 0;
            }
            catch (Exception e)
            {
                // Expected user-facing errors read best as plain messages; anything
                // else is a bug or an unexpected game layout and needs the details.
                bool expected = e is ArgumentException || e is OperationCanceledException ||
                    e is DirectoryNotFoundException || e is UnauthorizedAccessException;
                Console.Error.WriteLine(expected ? e.Message : e.ToString());
                if (e is UnauthorizedAccessException)
                    Console.Error.WriteLine("The game directory must be writable by your user.");
                Pause(noPause);
                return 1;
            }
        }

        static void SendFilesOver(string managed, string root, ResourceChanges resources, bool uninstalling)
        {
            var libs = Path.Combine(root, "SRML", "Libs");
            // The loader loads every DLL under Libs, including subfolders, so libraries left by older SRML
            // versions must not survive an update or uninstall.
            if (Directory.Exists(libs))
                foreach (var file in Directory.GetFiles(libs, "*.dll", SearchOption.AllDirectories)) resources.Delete(file);
            if (!uninstalling) Directory.CreateDirectory(libs);
            var assembly = Assembly.GetExecutingAssembly();
            foreach (var resource in assembly.GetManifestResourceNames())
            {
                if (!resource.StartsWith(embeddedResourcePath, StringComparison.Ordinal)) continue;
                var name = resource.Substring(embeddedResourcePath.Length);
                var path = Path.Combine(name.StartsWith("SRML", StringComparison.Ordinal) ? managed : libs, name);
                if (uninstalling) resources.Delete(path);
                else using (var source = assembly.GetManifestResourceStream(resource)) resources.Replace(path, source);
            }
            var umfHarmony = Path.Combine(root, "uModFramework", "Lib", "net462", "0Harmony.dll");
            if (!uninstalling && File.Exists(umfHarmony))
                using (var source = File.OpenRead(Path.Combine(libs, "0Harmony.dll"))) resources.Replace(umfHarmony, source);
        }

        static void Pause(bool noPause)
        {
            if (noPause) return;
            Console.Write("Press any key to exit...");
            Console.ReadKey(true);
        }
    }
}
