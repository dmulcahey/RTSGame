// Inspect emitted metadata only. Never load or execute player assemblies.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

int split = Array.IndexOf(args, "--");
if (split < 0 || split + 1 == args.Length) return Fail("Expected reserved identifiers followed by -- and player assemblies");
var reserved = new HashSet<string>(args.Take(split), StringComparer.Ordinal);
foreach (var file in args.Skip(split + 1))
{
    using var pe = new PEReader(File.OpenRead(file));
    var metadata = pe.GetMetadataReader();
    string assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
    if (reserved.Count > 0)
        foreach (var name in Identifiers(metadata))
            if (reserved.Contains(metadata.GetString(name)))
                return Fail($"{assembly}: reserved diagnostic identifier {metadata.GetString(name)} in production player");
    string TypeName(TypeReferenceHandle handle)
    {
        var type = metadata.GetTypeReference(handle);
        return metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
    }
    foreach (var handle in metadata.MemberReferences)
    {
        var member = metadata.GetMemberReference(handle);
        if (member.Parent.Kind != HandleKind.TypeReference) continue;
        string api = TypeName((TypeReferenceHandle)member.Parent) + "." + metadata.GetString(member.Name);
        if (api == "System.Diagnostics.Process.Start" || api == "System.GC.GetAllocatedBytesForCurrentThread")
            return Fail($"{assembly}: unimplemented IL2CPP API {api}");
    }
    foreach (var handle in metadata.TypeReferences)
        if (TypeName(handle) == "System.Diagnostics.ProcessStartInfo")
            return Fail($"{assembly}: unimplemented IL2CPP API ProcessStartInfo");

    if (assembly != "Crossing.Link") continue;
    bool spawn = false;
    foreach (var handle in metadata.MethodDefinitions)
    {
        var import = metadata.GetMethodDefinition(handle).GetImport();
        if (!import.Module.IsNil && metadata.GetString(import.Name) == "CrossingServerSpawn" &&
            metadata.GetString(metadata.GetModuleReference(import.Module).Name) == "CrossingWindow")
            spawn = true;
    }
    if (!spawn) return Fail("Crossing.Link: missing native CrossingServerSpawn binding");
}
return 0;

// Read declaration handles, including shared string-heap suffixes. User-facing
// literals and inactive branches cannot collide with the package identifier table.
static IEnumerable<StringHandle> Identifiers(MetadataReader metadata)
{
    foreach (var h in metadata.TypeDefinitions)
    {
        var type = metadata.GetTypeDefinition(h);
        yield return type.Namespace;
        yield return type.Name;
        foreach (var p in type.GetGenericParameters()) yield return metadata.GetGenericParameter(p).Name;
    }
    foreach (var h in metadata.FieldDefinitions) yield return metadata.GetFieldDefinition(h).Name;
    foreach (var h in metadata.PropertyDefinitions) yield return metadata.GetPropertyDefinition(h).Name;
    foreach (var h in metadata.EventDefinitions) yield return metadata.GetEventDefinition(h).Name;
    foreach (var h in metadata.MethodDefinitions)
    {
        var method = metadata.GetMethodDefinition(h);
        yield return method.Name;
        var import = method.GetImport();
        if (!import.Module.IsNil) yield return import.Name;
        foreach (var p in method.GetParameters()) yield return metadata.GetParameter(p).Name;
        foreach (var p in method.GetGenericParameters()) yield return metadata.GetGenericParameter(p).Name;
    }
}

static int Fail(string reason)
{
    Console.Error.WriteLine(reason);
    return 1;
}
