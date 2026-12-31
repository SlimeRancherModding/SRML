using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace SRMLInstaller
{
    static class GameFinder
    {
        private const String gameDLL = "Assembly-CSharp.dll";

        private const String gameName = "SlimeRancher";

        private const String gameNameWithSpace = "Slime Rancher";

        private static String dataFolder = gameName + "_Data";

        private const String epicPath = "C:/Program Files/Epic Games/";

        private const String drmfree64 = "C:/Program Files/";

        private const String drmfree32 = "C:/Program Files (x86)/";

        private static String exeToDLL = Path.Combine(dataFolder, Path.Combine("Managed", gameDLL));

        private static readonly string[] GameExes = { "SlimeRancher.exe", "SlimeRancher.x86_64", "SlimeRancher.x86" };

        static bool CheckForValidDllPath(string path)
        {
            if (Path.GetFileName(path) != gameDLL || !File.Exists(path)) return false;
            var parent = Directory.GetParent(path);
            return parent.Name == "Managed" && parent.Parent.Name == dataFolder && parent.Parent.Parent.GetFiles().Any((x) => GameExes.Contains(x.Name));
        }

        // Accepts the game directory, its data or Managed directory, or the assembly itself.
        static string TryResolveGame(string path)
        {
            var fullPath = Path.GetFullPath(path);
            return new[] { exeToDLL, Path.Combine("Managed", gameDLL), gameDLL, "" }
                .Select(relative => Path.GetFullPath(Path.Combine(fullPath, relative)))
                .FirstOrDefault(CheckForValidDllPath);
        }

        internal static string ResolveGame(string path)
        {
            return TryResolveGame(path) ??
                throw new ArgumentException($"No valid Slime Rancher installation at '{path}'. Supply the game directory containing SlimeRancher_Data and the game executable.");
        }

        // Identifies an installation reached through several links. Discovery can
        // continue with the plain path if the links cannot be resolved.
        static string InstallationIdentity(string dll)
        {
            try { return FileOperations.CanonicalPath(dll); }
            catch (IOException) { return dll; }
        }

        internal static IEnumerable<string> SteamLibraries(string steamRoot)
        {
            yield return steamRoot;
            var manifest = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(manifest)) yield break;
            string contents;
            try { contents = File.ReadAllText(manifest); }
            catch (IOException) { yield break; }
            catch (UnauthorizedAccessException) { yield break; }
            // Steam uses nested "path" entries, or numeric keys in older manifests.
            foreach (Match match in Regex.Matches(contents, "\"(?:path|[0-9]+)\"\\s*\"((?:\\\\.|[^\"\\\\])*)\""))
            {
                var path = match.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
                if (Path.IsPathRooted(path)) yield return path;
            }
        }

        internal static IEnumerable<string> FindCandidates(string home)
        {
            var steamRoots = new[]
            {
                Path.Combine(home, ".local/share/Steam"), Path.Combine(home, ".steam/steam"),
                Path.Combine(home, ".steam/root"),
                Path.Combine(home, ".var/app/com.valvesoftware.Steam/.local/share/Steam"),
                drmfree32 + "Steam", drmfree64 + "Steam"
            };
            var seenGames = new HashSet<string>(FileOperations.PathComparer);
            var roots = steamRoots.SelectMany(SteamLibraries)
                .Select(library => Path.Combine(library, "steamapps", "common"))
                .Concat(new[] { epicPath, drmfree64, drmfree32 });
            foreach (var root in roots)
                foreach (var name in new[] { gameNameWithSpace, gameName })
                {
                    var dll = TryResolveGame(Path.Combine(root, name));
                    if (dll != null && seenGames.Add(InstallationIdentity(dll))) yield return dll;
                }
        }

        public static String FindGame()
        {
            foreach (var path in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dll = TryResolveGame(path);
                if (dll != null) return dll;
            }
            var candidates = FindCandidates(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).ToList();
            if (candidates.Count == 0)
                throw new DirectoryNotFoundException("Could not locate Slime Rancher. Pass the game directory as an argument.");
            if (candidates.Count == 1) return candidates[0];
            if (Console.IsInputRedirected)
                throw new ArgumentException("Multiple installations found. Pass the desired game directory as an argument.");
            return SelectFromList(candidates);
        }

        static T SelectFromList<T>(List<T> elements)
        {
            
            for (int i = 0; i < elements.Count; i++)
            {
                Console.WriteLine($"{i+1} - {elements[i]}");
            }
            restart:
            Console.Write($"Please select an option from 1 to {elements.Count}: ");
            var answer = Console.ReadLine() ?? throw new OperationCanceledException("No installation selected.");
            if (Int32.TryParse(answer, out int val) && val <= elements.Count && val >= 1)
                return elements[val - 1];
            goto restart;
        }
    }
}
