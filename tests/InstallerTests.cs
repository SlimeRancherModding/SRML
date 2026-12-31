using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using SRMLInstaller;

class InstallerTests
{
    static string temp, installer;

    [DllImport("libc", EntryPoint = "symlink")]
    static extern int Symlink(string target, string link);

    [DllImport("libc", EntryPoint = "link")]
    static extern int HardLink(string target, string link);

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    static void AssertBytes(string path, byte[] expected, string message) =>
        Assert(File.ReadAllBytes(path).SequenceEqual(expected), message);

    static void Run(string executable, string argument, string workingDirectory, int expectedExitCode = 0)
    {
        bool managed;
        using (var file = File.OpenRead(executable)) managed = file.ReadByte() == 'M' && file.ReadByte() == 'Z';
        bool mono = managed && System.Type.GetType("Mono.Runtime") != null;
        var start = new ProcessStartInfo(mono ? "mono" : executable, mono ? "\"" + executable + "\" " + argument : argument)
        { WorkingDirectory = workingDirectory, UseShellExecute = false, RedirectStandardInput = true };
        using (var process = Process.Start(start))
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(30000)) { process.Kill(); throw new Exception("Process timed out"); }
            Assert(process.ExitCode == expectedExitCode, "Expected process exit code: " + argument);
        }
    }

    static void Install(string root, int expectedExitCode = 0) =>
        Run(installer, "\"" + root + "\" --install --no-pause", temp, expectedExitCode);

    static void Uninstall(string root, int expectedExitCode = 0) =>
        Run(installer, "\"" + root + "\" --uninstall --no-pause", temp, expectedExitCode);

    static string BackupPath(string filename) => Path.Combine(Path.GetDirectoryName(filename), "Assembly-CSharp_old.dll");

    static void AssertCalls(string filename, bool expected, string message)
    {
        using (var game = AssemblyDefinition.ReadAssembly(filename))
        {
            var awake = game.MainModule.GetType("GameContext").Methods.First(method => method.Name == "Awake");
            Assert(awake.Body.Instructions.Any(instruction => instruction.Operand is MethodReference method && method.Name == "LoadSRML") == expected, message);
        }
    }

    static void AssertNoBootstrap(string filename, string message)
    {
        using (var game = AssemblyDefinition.ReadAssembly(filename))
            Assert(!game.MainModule.GetType("GameContext").Methods.Any(method => method.Name == "LoadSRModLoader" || method.Name == "LoadSRML"), message);
    }

    // Mimics preloaders that load the game from bytes, leaving Assembly.Location empty.
    static void RunFromMemory(string filename)
    {
        ResolveEventHandler resolve = (sender, request) =>
        {
            string path = Path.Combine(Path.GetDirectoryName(filename), new System.Reflection.AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? System.Reflection.Assembly.Load(File.ReadAllBytes(path)) : null;
        };
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try
        {
            var game = System.Reflection.Assembly.Load(File.ReadAllBytes(filename));
            Assert(string.IsNullOrEmpty(game.Location), "In-memory game fixture has no location");
            game.GetType("GameContext").GetMethod("LoadSRModLoader").Invoke(null, null);
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= resolve; }
    }

    static MethodDefinition Method(TypeDefinition type, string name)
    {
        var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, type.Module.TypeSystem.Void);
        type.Methods.Add(method);
        return method;
    }

    static TypeDefinition Type(ModuleDefinition module, string ns, string name)
    {
        var type = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(type);
        return type;
    }

    static string CreateGame(string root)
    {
        string managed = Path.Combine(root, "SlimeRancher_Data", "Managed");
        Directory.CreateDirectory(managed);
        File.WriteAllText(Path.Combine(root, "SlimeRancher.x86_64"), "fixture");
        using (var unity = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("UnityEngine.CoreModule", new Version(0, 0)), "UnityEngine.CoreModule", ModuleKind.Dll))
        using (var game = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Assembly-CSharp", new Version(0, 0)), "Assembly-CSharp", ModuleKind.Console))
        {
            var log = Method(Type(unity.MainModule, "UnityEngine", "Debug"), "Log");
            log.Parameters.Add(new ParameterDefinition(unity.MainModule.TypeSystem.Object));
            log.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            var quit = Method(Type(unity.MainModule, "UnityEngine", "Application"), "Quit");
            quit.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            var dataPath = Method(quit.DeclaringType, "get_dataPath");
            dataPath.ReturnType = unity.MainModule.TypeSystem.String;
            dataPath.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, Path.Combine(root, "SlimeRancher_Data")));
            dataPath.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            var awake = Method(Type(game.MainModule, "", "GameContext"), "Awake");
            awake.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "fixture"));
            awake.Body.Instructions.Add(Instruction.Create(OpCodes.Call, game.MainModule.ImportReference(log)));
            awake.Body.Instructions.Add(Instruction.Create(OpCodes.Call, game.MainModule.ImportReference(quit)));
            awake.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            game.MainModule.EntryPoint = awake;
            unity.Write(Path.Combine(managed, "UnityEngine.CoreModule.dll"));
            game.Write(Path.Combine(managed, "Assembly-CSharp.dll"));
        }
        return Path.Combine(managed, "Assembly-CSharp.dll");
    }

    static void MakeLegacyPatch(string filename)
    {
        using (var game = AssemblyDefinition.ReadAssembly(filename, new ReaderParameters { InMemory = true }))
        {
            // The call in Awake refers to this definition, so it is renamed too.
            game.MainModule.GetType("GameContext").Methods.First(method => method.Name == "LoadSRModLoader").Name = "LoadSRML";
            game.Write(filename);
        }
    }

    static void TestLegacyPatch()
    {
        string root = Path.Combine(temp, "Legacy patch");
        string filename = CreateGame(root);
        byte[] original = File.ReadAllBytes(filename);
        string backup = BackupPath(filename);
        Install(root);
        MakeLegacyPatch(filename);
        AssertCalls(filename, true, "Legacy fixture calls LoadSRML");
        Install(root);
        AssertBytes(backup, original, "Legacy updates preserve the original backup");
        AssertCalls(filename, false, "Updating removes the legacy call");
        MakeLegacyPatch(filename);
        File.Copy(filename, backup, true);
        Uninstall(root);
        AssertCalls(filename, false, "Uninstall removes the legacy call from a backup");
        AssertNoBootstrap(filename, "Uninstall removes the bootstrap from a legacy backup");
    }

    static void TestFailedInstall()
    {
        string root = Path.Combine(temp, "Failed installation");
        string filename = CreateGame(root);
        string managed = Path.GetDirectoryName(filename);
        byte[] original = File.ReadAllBytes(filename);
        string libs = Path.Combine(root, "SRML", "Libs");
        Directory.CreateDirectory(libs);
        string harmony = Path.Combine(libs, "0Harmony.dll");
        File.WriteAllText(harmony, "previous runtime library");
        string blocked = Path.Combine(libs, "System.Runtime.Serialization.dll");
        Directory.CreateDirectory(blocked);
        Install(root, 1);
        AssertBytes(filename, original, "A resource failure leaves the game assembly unchanged");
        Assert(File.ReadAllText(harmony) == "previous runtime library", "A resource failure restores existing libraries");
        Assert(!File.Exists(Path.Combine(managed, "SRML.dll")), "A resource failure removes partially deployed loader files");
        Directory.Delete(blocked);
        Directory.CreateDirectory(BackupPath(filename));
        Install(root, 1);
        AssertBytes(filename, original, "A failed replacement preserves the original assembly");
        Assert(!File.Exists(Path.Combine(managed, "Assembly-CSharp_patched.dll")), "A failed replacement removes the staged assembly");
        Assert(File.ReadAllText(harmony) == "previous runtime library", "A failed replacement restores existing libraries");
        Assert(!File.Exists(Path.Combine(managed, "SRML.dll")), "A failed replacement removes newly deployed loader files");
    }

    // Discovery also searches the default Windows folders, where a real game may be installed.
    static string[] FindFixtures(string home) =>
        GameFinder.FindCandidates(home).Where(dll => dll.StartsWith(temp, StringComparison.OrdinalIgnoreCase)).ToArray();

    static void TestGameFinder()
    {
        string root = Path.Combine(temp, "Discovery with spaces");
        string filename = CreateGame(root);
        string managed = Path.GetDirectoryName(filename);
        Assert(GameFinder.ResolveGame(root) == filename, "Native executable accepted");
        Assert(GameFinder.ResolveGame(managed) == filename, "Managed directory accepted");
        Assert(GameFinder.ResolveGame(managed + Path.DirectorySeparatorChar) == filename, "Managed directory with a trailing separator accepted");
        Assert(GameFinder.ResolveGame(filename) == filename, "Assembly path accepted");
        File.Move(Path.Combine(root, "SlimeRancher.x86_64"), Path.Combine(root, "SlimeRancher.exe"));
        Assert(GameFinder.ResolveGame(root) == filename, "Windows executable still accepted");
        File.Delete(Path.Combine(root, "SlimeRancher.exe"));
        bool invalid = false;
        try { GameFinder.ResolveGame(root); } catch (ArgumentException) { invalid = true; }
        Assert(invalid, "Incomplete installation rejected");

        string steam = Path.Combine(temp, "home", ".local", "share", "Steam");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        string library = Path.Combine(temp, "Extra Steam Library");
        string extraGame = Path.Combine(library, "steamapps", "common", "Slime Rancher");
        string extraDll = CreateGame(extraGame);
        string manifest = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        File.WriteAllText(manifest, "\"libraryfolders\" { \"0\" { \"path\" \"" + library + "\" } }");
        Assert(FindFixtures(Path.Combine(temp, "home")).Contains(extraDll), "Modern Steam library discovered");
        if (Path.DirectorySeparatorChar == '/')
        {
            string aliasHome = Path.Combine(temp, "alias-home");
            string primarySteam = Path.Combine(aliasHome, ".local", "share", "Steam");
            CreateGame(Path.Combine(primarySteam, "steamapps", "common", "Slime Rancher"));
            Directory.CreateDirectory(Path.Combine(aliasHome, ".steam"));
            Assert(Symlink(primarySteam, Path.Combine(aliasHome, ".steam", "steam")) == 0, "Steam alias fixture created");
            Assert(FindFixtures(aliasHome).Length == 1, "Steam symlink aliases do not duplicate the same installation");
        }
    }

    static void TestBootstrap()
    {
        string root = Path.Combine(temp, "Bootstrap with spaces");
        string filename = CreateGame(root);
        string managed = Path.GetDirectoryName(filename);
        Directory.CreateDirectory(Path.Combine(root, "SRML", "Libs"));
        string marker = Path.Combine(temp, "preload-ran");
        using (var loader = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("SRML", new Version(0, 0)), "SRML", ModuleKind.Dll))
        {
            var preload = Method(Type(loader.MainModule, "SRML", "Main"), "PreLoad");
            preload.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, marker));
            preload.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "loaded"));
            preload.Body.Instructions.Add(Instruction.Create(OpCodes.Call, loader.MainModule.ImportReference(typeof(File).GetMethod("WriteAllText", new[] { typeof(string), typeof(string) }))));
            preload.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            loader.Write(Path.Combine(managed, "SRML.dll"));
            using (var patcher = new Patcher(filename, preload)) { patcher.Patch(); patcher.Save(); }
        }
        Run(filename, "", temp);
        Assert(File.Exists(marker), "Bootstrap loads SRML from an unrelated working directory");
        File.Delete(marker);
        RunFromMemory(filename);
        Assert(File.Exists(marker), "Bootstrap works when the game assembly is loaded from memory");
        File.Delete(marker);
        Directory.CreateDirectory(marker);
        Run(filename, "", temp);
        Assert(Directory.Exists(marker), "Bootstrap handles a loader exception without an unhandled exception");
    }

    static void TestPublicizerKeepsInput()
    {
        string input = CreateGame(Path.Combine(temp, "Publicize"));
        byte[] original = File.ReadAllBytes(input);
        Assert(Publicize.Main(new[] { input, input }) == 1, "Publicizing in place is rejected");
        if (Path.DirectorySeparatorChar == '/')
        {
            string symlink = Path.Combine(temp, "symlink.dll"), hardlink = Path.Combine(temp, "hardlink.dll");
            Assert(Symlink(input, symlink) == 0 && Publicize.Main(new[] { input, symlink }) == 1, "Publicizing through a symlink to the input is rejected");
            Assert(HardLink(input, hardlink) == 0 && Publicize.Main(new[] { input, hardlink }) == 0, "A hard link to the input is replaced");
        }
        AssertBytes(input, original, "The publicizer never changes its input");
    }

    static void TestUpdateAndUninstall()
    {
        string root = Path.Combine(temp, "Game with spaces");
        string filename = CreateGame(root);
        string managed = Path.GetDirectoryName(filename);
        string libs = Path.Combine(root, "SRML", "Libs");
        byte[] original = File.ReadAllBytes(filename);
        Install(root);
        File.WriteAllText(Path.Combine(libs, "keep.txt"), "unrelated library");
        File.WriteAllText(Path.Combine(libs, "StaleLegacy.dll"), "library from an older SRML");
        File.WriteAllText(Path.Combine(libs, "SRML.dll"), "loader misplaced among the libraries");
        string nested = Path.Combine(libs, "old", "0Harmony.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(nested));
        File.WriteAllText(nested, "older library with a current name");
        Run(installer, "--install --no-pause", root);
        Assert(!File.Exists(nested), "Install removes stale libraries from subfolders");
        Assert(!File.Exists(Path.Combine(libs, "StaleLegacy.dll")), "Install removes libraries that SRML no longer ships");
        Assert(!File.Exists(Path.Combine(libs, "SRML.dll")), "Install removes a loader misplaced among the libraries");
        Install(root);
        AssertBytes(BackupPath(filename), original, "Updates preserve the original backup");
        using (var game = AssemblyDefinition.ReadAssembly(filename))
        {
            Assert(game.MainModule.GetType("GameContext").Methods.Count(method => method.Name == "LoadSRModLoader") == 1, "Updates keep one bootstrap method");
            Assert(!game.MainModule.AssemblyReferences.Any(reference => reference.Name == "System.Private.CoreLib" || reference.Name == "System.Runtime"), "Bootstrap references the game's runtime rather than the installer's runtime");
        }
        Assert(File.Exists(Path.Combine(libs, "0Harmony.dll")), "Installer deploys runtime libraries");
        Assert(File.Exists(Path.Combine(libs, "System.ServiceModel.Internals.dll")), "Installer deploys the serialization library's dependency");
        File.WriteAllText(nested, "nested library");
        Uninstall(root);
        AssertBytes(filename, original, "Uninstall restores the exact original assembly");
        Assert(File.Exists(Path.Combine(libs, "keep.txt")), "Unrelated library files preserved");
        Assert(!Directory.GetFiles(libs, "*.dll", SearchOption.AllDirectories).Any(), "Uninstall removes every library the loader would load");
        Assert(!File.Exists(Path.Combine(managed, "SRML.dll")), "Loader removed on uninstall");
        Install(root);
        byte[] updatedOriginal = File.ReadAllBytes(CreateGame(root));
        Assert(!updatedOriginal.SequenceEqual(original), "Game update fixture differs from the original version");
        Install(root);
        AssertBytes(BackupPath(filename), updatedOriginal, "Reinstall backs up the updated game version");
        AssertBytes(Path.Combine(managed, "Assembly-CSharp_old_1.dll"), original, "Stale backup is archived without losing the previous original");
        Install(root);
        Uninstall(root);
        AssertBytes(filename, updatedOriginal, "Uninstall after a game update restores the updated original");
        Install(root);
        File.Delete(BackupPath(filename));
        Install(root);
        Assert(!File.Exists(BackupPath(filename)), "Updating without a backup does not save a patched DLL as the original");
        Uninstall(root);
        AssertNoBootstrap(filename, "Uninstall without a backup removes the bootstrap");
    }

    static void Main(string[] args)
    {
        installer = Path.GetFullPath(args[0]);
        temp = Path.Combine(Path.GetTempPath(), "srml-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(temp);
        // Windows may report the temporary directory with a short name such as BIGD~1.
        temp = Path.GetFullPath(temp);
        try
        {
            TestGameFinder();
            TestBootstrap();
            TestLegacyPatch();
            TestFailedInstall();
            TestPublicizerKeepsInput();
            TestUpdateAndUninstall();
        }
        finally { Directory.Delete(temp, true); }
    }
}
