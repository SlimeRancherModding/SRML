using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MethodAttributes = Mono.Cecil.MethodAttributes;

namespace SRMLInstaller
{
    class Patcher : IDisposable
    {
        private AssemblyDefinition curAssembly;
        private DefaultAssemblyResolver resolver;
        private MethodDefinition target;
        private MethodReference methodToPatchIn;
        private String filename;
        public bool WasPatched { get; }
        public Patcher(String filename,MethodReference methodToPatchIn)
        {
            Init(filename);
            WasPatched = IsPatched();
            this.methodToPatchIn = methodToPatchIn;
            this.filename = filename;
        }

        private void Init(string filename)
        {
            try
            {
                resolver = new DefaultAssemblyResolver();
                resolver.AddSearchDirectory(Path.GetDirectoryName(filename));
                curAssembly = AssemblyDefinition.ReadAssembly(filename,new ReaderParameters() { AssemblyResolver = resolver});
            }
            catch
            {
                throw new Exception($"Couldn't find {filename}!");
            }

            target = FindTarget();
        }

        MethodDefinition FindTarget()
        {
            return curAssembly.MainModule.GetType("GameContext").Methods.First((x) => x.Name == "Awake");
        }

        // LoadSRML is the name used by older installers.
        static bool IsLoaderMethod(MethodReference method) => method.Name == "LoadSRModLoader" || method.Name == "LoadSRML";

        public bool IsPatched()
        {
            return target.Body.Instructions[0].OpCode == OpCodes.Call && target.Body.Instructions[0].Operand is MethodReference method &&
                (method.Name == "PreLoad" && method.DeclaringType.FullName == "SRML.Main" ||
                 IsLoaderMethod(method) && method.DeclaringType.FullName == target.DeclaringType.FullName);
        }

        static TypeReference CoreType(ModuleDefinition module, string ns, string name, bool valueType = false)
        {
            return new TypeReference(ns, name, module, module.TypeSystem.CoreLibrary, valueType);
        }

        static MethodReference StaticMethod(TypeReference type, string name, TypeReference result, params TypeReference[] parameters)
        {
            var method = new MethodReference(name, result, type);
            foreach (var parameter in parameters) method.Parameters.Add(new ParameterDefinition(parameter));
            return method;
        }

        IEnumerable<Instruction> GetLoadingInstructions(ILProcessor proc,ModuleDefinition def,TypeReference application)
        {
            // References must use the game's core library, even when this installer
            // runs on modern .NET or as native code rather than under Mono.
            var assembly = CoreType(def, "System.Reflection", "Assembly");
            var path = CoreType(def, "System.IO", "Path");
            var directory = CoreType(def, "System.IO", "Directory");
            // Assembly.Location is empty when a preloader loads the game from memory,
            // so ask Unity for the data directory instead.
            yield return proc.Create(OpCodes.Call, StaticMethod(application, "get_dataPath", def.TypeSystem.String));
            yield return proc.Create(OpCodes.Call, StaticMethod(path, "GetDirectoryName", def.TypeSystem.String, def.TypeSystem.String));
            yield return proc.Create(OpCodes.Ldstr, "SRML/Libs");
            yield return proc.Create(OpCodes.Call, StaticMethod(path, "Combine", def.TypeSystem.String, def.TypeSystem.String, def.TypeSystem.String));
            yield return proc.Create(OpCodes.Ldstr, "*.dll");
            yield return proc.Create(OpCodes.Ldc_I4_1);
            yield return proc.Create(OpCodes.Call, StaticMethod(directory, "GetFiles", new ArrayType(def.TypeSystem.String),
                def.TypeSystem.String, def.TypeSystem.String, CoreType(def, "System.IO", "SearchOption", true)));

            yield return proc.Create(OpCodes.Stloc_0);
            yield return proc.Create(OpCodes.Ldc_I4_0);
            yield return proc.Create(OpCodes.Stloc_1);
            var seventeen = proc.Create(OpCodes.Ldloc_1);
            yield return proc.Create(OpCodes.Br_S, seventeen);
            var eight = proc.Create(OpCodes.Ldloc_0);
            yield return eight;
            yield return proc.Create(OpCodes.Ldloc_1);
            yield return proc.Create(OpCodes.Ldelem_Ref);
            yield return proc.Create(OpCodes.Call, StaticMethod(assembly, "LoadFrom", assembly, def.TypeSystem.String));
            yield return proc.Create(OpCodes.Pop);
            yield return proc.Create(OpCodes.Ldloc_1);
            yield return proc.Create(OpCodes.Ldc_I4_1);
            yield return proc.Create(OpCodes.Add);
            yield return proc.Create(OpCodes.Stloc_1);
            yield return seventeen;
            yield return proc.Create(OpCodes.Ldloc_0);
            yield return proc.Create(OpCodes.Ldlen);
            yield return proc.Create(OpCodes.Conv_I4);
            yield return proc.Create(OpCodes.Blt_S, eight);

        }

        public MethodDefinition AddLoadMethod()
        {
            var method = new MethodDefinition("LoadSRModLoader", MethodAttributes.Public|MethodAttributes.Static,target.Module.TypeSystem.Void);
            method.Body.Variables.Add(new VariableDefinition(new ArrayType(curAssembly.MainModule.TypeSystem.String)));
            method.Body.Variables.Add(new VariableDefinition(curAssembly.MainModule.TypeSystem.Int32));
            var proc = method.Body.GetILProcessor();
            var maincall = target.Body.GetILProcessor().Create(OpCodes.Call, curAssembly.MainModule.ImportReference(methodToPatchIn));
            if (!curAssembly.MainModule.TryGetTypeReference("UnityEngine.Debug", out var reference))
                throw new Exception("Couldn't find UnityEngine.Debug");
            var logref = new MethodReference("Log", curAssembly.MainModule.TypeSystem.Void, reference);
            logref.Parameters.Add(new ParameterDefinition(curAssembly.MainModule.TypeSystem.Object));
            var onfailwrite = proc.Create(OpCodes.Call,logref);

            if (!curAssembly.MainModule.TryGetTypeReference("UnityEngine.Application", out var quitreference))
                throw new Exception("Couldn't find UnityEngine.Application");

            var applicationquit = proc.Create(OpCodes.Call,new MethodReference("Quit",curAssembly.MainModule.TypeSystem.Void,quitreference));

            var ret = proc.Create(OpCodes.Ret);
            var leave = proc.Create(OpCodes.Leave, ret);

            var mainret = proc.Create(OpCodes.Leave, ret);

            foreach (var v in GetLoadingInstructions(proc,curAssembly.MainModule,quitreference))
            {
                proc.Append(v);
            }

            proc.Append(maincall);


            proc.InsertAfter(maincall, mainret);
            proc.InsertAfter(mainret,onfailwrite);
            proc.InsertAfter(onfailwrite,applicationquit);
            proc.InsertAfter(applicationquit,leave);
            proc.InsertAfter(leave,ret);

            var handler = new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                TryStart = method.Body.Instructions.First(),
                TryEnd = onfailwrite,
                HandlerStart = onfailwrite,
                HandlerEnd = ret,
                CatchType = CoreType(curAssembly.MainModule, "System", "Exception"),
            };
            


            method.Body.ExceptionHandlers.Add(handler);

            target.DeclaringType.Methods.Add(method);

            return method;
        }

        public void Patch()
        {
            Unpatch();
            var proc = target.Body.GetILProcessor();
            proc.InsertBefore(target.Body.Instructions[0],proc.Create(OpCodes.Call,AddLoadMethod()));

        }

        // Returns whether there was anything to remove.
        bool Unpatch()
        {
            bool changed = false;
            var processor = target.Body.GetILProcessor();
            while (IsPatched())
            {
                processor.Remove(target.Body.Instructions[0]);
                changed = true;
            }
            foreach (var method in target.DeclaringType.Methods.Where(IsLoaderMethod).ToArray())
                changed |= target.DeclaringType.Methods.Remove(method);
            return changed;
        }

        bool CheckOrDelete(String path)
        {
            if (!File.Exists(path)) return true;
            Console.Write($"Found {Path.GetFileName(path)} in target directory! Delete? (y/n): ");
            if (Console.ReadLine() == "y")
            {
                Console.WriteLine("Deleting and continuing...");
                File.Delete(path);
                return true;
            }
            Console.WriteLine("Aborting...");
            return false;
        }

        string SiblingPath(string suffix) => Path.Combine(Path.GetDirectoryName(filename),
            Path.GetFileNameWithoutExtension(filename) + suffix + ".dll");

        // A leftover staged file would block every later unattended run.
        void ReplaceAssembly(string staged, string backup)
        {
            try
            {
                curAssembly.Write(staged);
                Dispose();
                // Replace the live DLL atomically. A failed replacement leaves it intact.
                File.Replace(staged, filename, backup);
            }
            finally
            {
                try { File.Delete(staged); }
                catch (Exception error) { Console.Error.WriteLine($"Could not delete '{staged}': {error.Message}"); }
            }
        }

        public void Save()
        {
            string patchedname = SiblingPath("_patched");
            string oldname = SiblingPath("_old");
            if (!CheckOrDelete(patchedname)) throw new Exception("Cannot continue installation while this file exists!");
            string archived = null;
            if (!WasPatched && File.Exists(oldname))
            {
                // Keep an older game's backup without using it for this version.
                int index = 1;
                do archived = SiblingPath("_old_" + index++);
                while (File.Exists(archived) || Directory.Exists(archived));
                File.Move(oldname, archived);
            }
            try
            {
                ReplaceAssembly(patchedname, WasPatched ? null : oldname);
            }
            catch
            {
                if (archived != null && !File.Exists(oldname)) File.Move(archived, oldname);
                throw;
            }
            if (archived != null) Console.WriteLine($"Previous game backup kept at {archived}");
        }

        public void Dispose()
        {
            curAssembly?.Dispose();
            resolver?.Dispose();
        }

        public void Uninstall()
        {
            string oldname = SiblingPath("_old");
            string patchedname = SiblingPath("_patched");
            bool hasBackup = File.Exists(oldname);
            if (hasBackup)
            {
                Dispose();
                Init(oldname);
            }
            else
            {
                Console.WriteLine($"Couldn't find old {Path.GetFileName(filename)}!");
                Console.WriteLine("Attempting forceful uninstallation...");
            }
            // Backups made by older installers may themselves contain a loader call.
            // Clean backups are restored byte for byte rather than rewritten.
            if (!Unpatch() && hasBackup)
            {
                Dispose();
                File.Replace(oldname, filename, null);
            }
            else
            {
                if (!CheckOrDelete(patchedname)) throw new Exception("Cannot continue uninstallation while this file exists!");
                ReplaceAssembly(patchedname, null);
                if (hasBackup) File.Delete(oldname);
            }
            Console.WriteLine("Unpatching Successful!");
        }
    }
}
