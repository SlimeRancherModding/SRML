using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using SRMLInstaller;

class Publicize
{
    internal static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2)
                throw new ArgumentException("Usage: SRML.Publicize.exe input/Assembly-CSharp.dll output/Assembly-CSharp.dll");
            string input = Path.GetFullPath(args[0]);
            string output = Path.GetFullPath(args[1]);
            if (FileOperations.PathComparer.Equals(FileOperations.CanonicalPath(input), FileOperations.CanonicalPath(output)))
                throw new ArgumentException("The output must be a separate build reference, not the installed game assembly.");

            Directory.CreateDirectory(Path.GetDirectoryName(output));
            using (var publicized = new MemoryStream())
            {
                using (var resolver = new DefaultAssemblyResolver())
                {
                    resolver.AddSearchDirectory(Path.GetDirectoryName(input));
                    using (var assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { AssemblyResolver = resolver }))
                    {
                        foreach (var type in assembly.MainModule.GetTypes())
                        {
                            if (type.Name == "<Module>") continue;
                            if (type.IsNested) type.IsNestedPublic = true;
                            else type.IsPublic = true;
                            foreach (var method in type.Methods) method.IsPublic = true;
                            // Public event backing fields make C# event subscriptions ambiguous.
                            foreach (var field in type.Fields.Where(field => !type.Events.Any(evt => evt.Name == field.Name)))
                                field.IsPublic = true;
                        }
                        assembly.Write(publicized);
                    }
                }
                // The input is closed before replacing the output directory entry,
                // which may be a hard link to it.
                publicized.Position = 0;
                FileOperations.WriteAtomically(output, publicized);
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
