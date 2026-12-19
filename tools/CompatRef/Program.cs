using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Build tool only. Give the C# compiler the signatures of both pinned game
// branches, notably the two NetHost virtuals. Never touch a game directory,
// never copy a game method body between versions or include this reference
// in a mod. The output is only used as a Private=false compiler reference.
if (args.Length != 4) throw new ArgumentException("Expected stable and beta publicized APIs, build directory and beta runtime directory.");
string Check(string file, string expected)
{
    if (!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).Equals(expected,StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException("Unexpected reference build.");
    return file;
}
var stable=Check(args[0],"c6b690111c74fc1e347a37e06fe47c2cf39532a56ff4b539d76dbe6acdcf728f");
var beta=Check(args[1],"9a9bed52ed0030be4ef374e300aa1bf0acb1def3597e5d5045916c24032d5a9a");
using var a=ModuleDefinition.ReadModule(stable);
using var resolver=new DefaultAssemblyResolver();
resolver.AddSearchDirectory(args[3]);
using var b=ModuleDefinition.ReadModule(beta,new ReaderParameters{AssemblyResolver=resolver});
TypeReference Map(TypeReference type)
{
    if (type is ByReferenceType br) return new ByReferenceType(Map(br.ElementType));
    if (type is GenericInstanceType generic)
    {
        var result=new GenericInstanceType(Map(generic.ElementType));
        foreach(var arg in generic.GenericArguments)result.GenericArguments.Add(Map(arg));
        return result;
    }
    if(type.Scope==a)return b.GetType(type.FullName)??throw new MissingMemberException(type.FullName);
    return b.ImportReference(type);
}
void Signature(string type, string name, int parameters)
{
    var original=a.Types.Single(t=>t.Name==type);
    var target=b.GetType(original.FullName);
    var source=original.Methods.Single(m=>m.Name==name && m.Parameters.Count==parameters);
    var method=new MethodDefinition(name,source.Attributes,Map(source.ReturnType));
    foreach(var p in source.Parameters)
    {
        var copy=new ParameterDefinition(p.Name,p.Attributes,Map(p.ParameterType));
        if(p.HasConstant)copy.Constant=p.Constant;
        method.Parameters.Add(copy);
    }
    target.Methods.Add(method);
    if(!method.IsAbstract)
    {
        var il=method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Throw);
    }
    if(source.IsGetter)
    {
        var property=new PropertyDefinition(name[4..],PropertyAttributes.None,method.ReturnType){GetMethod=method};
        target.Properties.Add(property);
    }
}
Signature("NetHost","DisconnectClient",3);
Signature("Hook","ModifyHpLost",9);
Signature("StartRunLobby","TryAddPlayerInFirstAvailableSlot",4);
Signature("MerchantRoom","get_Inventories",0);
Signature("MerchantEntry","OnTryPurchaseWrapper",2);
Signature("MerchantCardRemovalEntry","OnTryPurchaseWrapper",3);
Signature("OneOffSynchronizer","DoMerchantCardRemoval",3);
Signature("PickRelicAction",".ctor",2);
var lobby=a.Types.Single(t=>t.Name=="StartRunLobbyPlayer");
var asc=lobby.Fields.Single(f=>f.Name=="maxMultiplayerAscensionUnlocked");
b.GetType(lobby.FullName).Fields.Add(new FieldDefinition(asc.Name,asc.Attributes,Map(asc.FieldType)));
var outDir=Directory.CreateDirectory(args[2]);
var output=Path.Combine(outDir.FullName,"sts2.compile-only.dll");
if (Path.GetFullPath(output).Equals(Path.GetFullPath(stable),StringComparison.OrdinalIgnoreCase) ||
    Path.GetFullPath(output).Equals(Path.GetFullPath(beta),StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Do not overwrite an input.");
b.Write(output, new WriterParameters{DeterministicMvid=true,Timestamp=0});
Console.WriteLine("Combined reference ready (compile only).");
