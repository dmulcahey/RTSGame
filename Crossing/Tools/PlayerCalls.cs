// Inspect emitted references only. Never load or execute player assemblies.
using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

foreach (var file in args)
{
    using var pe = new PEReader(File.OpenRead(file));
    var metadata = pe.GetMetadataReader();
    string assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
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

static int Fail(string reason)
{
    Console.Error.WriteLine(reason);
    return 1;
}
