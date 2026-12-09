// Windows version of the API check: resolves every member reference in an assembly against the
// .NET Framework actually installed on this PC. Anything that would throw "Method not found" at
// runtime shows up here instead.
//   api_audit_win.exe <assembly>               -> exit 1 + list if anything is missing
//   api_audit_win.exe --resources <assembly>   -> prints embedded resource names
using System;
using System.Reflection;

static class ApiAuditWin
{
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--resources")
        {
            foreach (string n in Assembly.LoadFrom(args[1]).GetManifestResourceNames()) Console.WriteLine(n);
            return 0;
        }
        Module module = Assembly.LoadFrom(args[0]).ManifestModule;
        int missing = 0, checkedCount = 0;
        // 0x01 = TypeRef table, 0x0A = MemberRef table
        foreach (int table in new[] { 0x01000000, 0x0A000000 })
        {
            for (int row = 1; ; row++)
            {
                int token = table | row;
                try
                {
                    if (table == 0x01000000) module.ResolveType(token); else module.ResolveMember(token);
                    checkedCount++;
                }
                catch (ArgumentOutOfRangeException) { break; }       // past the end of the table
                catch (ArgumentException) { checkedCount++; }         // generic member needing context: exists
                catch (Exception e)
                {
                    checkedCount++;
                    missing++;
                    Console.WriteLine("MISSING 0x" + token.ToString("X8") + ": " + e.GetType().Name + ": " + e.Message);
                }
            }
        }
        Console.WriteLine("checked " + checkedCount + " references, " + missing + " missing");
        return missing == 0 ? 0 : 1;
    }
}
