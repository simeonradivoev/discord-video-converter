// Checks that every framework method/field/type an assembly uses exists in the .NET Framework 4.5
// reference assemblies (i.e. on any Windows 10/11 PC). Runs under mono with Mono.Cecil.
//   mono api_audit_cecil.exe <assembly> <reference-assembly-dir>      -> exit 1 + list if anything is missing
//   mono api_audit_cecil.exe --resources <assembly>                   -> prints embedded resource names
// Regression for: Setup.exe crashed with "Method not found: System.String.Split(Char, ...)".
using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;

class RefResolver : IAssemblyResolver
{
    readonly string dir;
    readonly Dictionary<string, AssemblyDefinition> cache = new Dictionary<string, AssemblyDefinition>();
    public RefResolver(string dir) { this.dir = dir; }
    public AssemblyDefinition Resolve(AssemblyNameReference name) { return Resolve(name, new ReaderParameters()); }
    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters p)
    {
        AssemblyDefinition a;
        if (cache.TryGetValue(name.Name, out a)) return a;
        string path = Path.Combine(dir, name.Name + ".dll");
        if (!File.Exists(path)) throw new AssemblyResolutionException(name);
        a = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = this });
        cache[name.Name] = a;
        return a;
    }
    public void Dispose() { }
}

static class ApiAudit
{
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--resources")
        {
            foreach (Resource r in AssemblyDefinition.ReadAssembly(args[1]).MainModule.Resources) Console.WriteLine(r.Name);
            return 0;
        }
        var resolver = new RefResolver(args[1]);
        ModuleDefinition module = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver });
        int missing = 0, checkedCount = 0;
        foreach (TypeReference t in module.GetTypeReferences())
        {
            checkedCount++;
            TypeDefinition d = null;
            try { d = t.Resolve(); } catch (AssemblyResolutionException) { }
            if (d == null) { Console.WriteLine("MISSING type " + t.FullName); missing++; }
        }
        foreach (MemberReference m in module.GetMemberReferences())
        {
            checkedCount++;
            IMemberDefinition d = null;
            try
            {
                var mr = m as MethodReference;
                var fr = m as FieldReference;
                if (mr != null) d = mr.Resolve(); else if (fr != null) d = fr.Resolve();
            }
            catch (AssemblyResolutionException) { }
            if (d == null) { Console.WriteLine("MISSING " + m.FullName); missing++; }
        }
        Console.WriteLine("checked " + checkedCount + " references, " + missing + " missing");
        return missing == 0 ? 0 : 1;
    }
}
