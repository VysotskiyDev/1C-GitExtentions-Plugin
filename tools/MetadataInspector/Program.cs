using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Reflection;
using System.Collections.Immutable;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: MetadataInspector <assembly-path> [type-filter]");
    Environment.Exit(2);
}

var assemblyPath = args[0];
var filter = args.Length > 1 ? args[1] : string.Empty;

using var stream = File.OpenRead(assemblyPath);
using var peReader = new PEReader(stream);
var reader = peReader.GetMetadataReader();

foreach (var handle in reader.TypeDefinitions)
{
    var type = reader.GetTypeDefinition(handle);
    var ns = reader.GetString(type.Namespace);
    var name = reader.GetString(type.Name);
    var fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";

    if (!string.IsNullOrEmpty(filter) &&
        fullName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
    {
        continue;
    }

    Console.WriteLine(fullName);
    Console.WriteLine($"  Attributes: {type.Attributes}");

    foreach (var ifaceHandle in type.GetInterfaceImplementations())
    {
        var iface = reader.GetInterfaceImplementation(ifaceHandle);
        Console.WriteLine($"  Implements: {FormatType(reader, iface.Interface)}");
    }

    foreach (var methodHandle in type.GetMethods())
    {
        var method = reader.GetMethodDefinition(methodHandle);
        var signature = method.DecodeSignature(new SignatureTypeProvider(reader), null);
        var parameters = method.GetParameters()
            .Select(p => reader.GetParameter(p))
            .Where(p => p.SequenceNumber > 0)
            .OrderBy(p => p.SequenceNumber)
            .Select((p, index) => $"{signature.ParameterTypes[index]} {reader.GetString(p.Name)}");
        Console.WriteLine($"  Method: {signature.ReturnType} {reader.GetString(method.Name)}({string.Join(", ", parameters)})");
    }

    foreach (var propertyHandle in type.GetProperties())
    {
        var property = reader.GetPropertyDefinition(propertyHandle);
        Console.WriteLine($"  Property: {reader.GetString(property.Name)}");
    }

    foreach (var attrHandle in type.GetCustomAttributes())
    {
        var attr = reader.GetCustomAttribute(attrHandle);
        Console.WriteLine($"  Attribute: {FormatAttributeType(reader, attr.Constructor)}");
    }

    Console.WriteLine();
}

static string FormatAttributeType(MetadataReader reader, EntityHandle constructorHandle)
{
    return constructorHandle.Kind switch
    {
        HandleKind.MemberReference => FormatType(reader, reader.GetMemberReference((MemberReferenceHandle)constructorHandle).Parent),
        HandleKind.MethodDefinition => FormatTypeDefinition(reader, reader.GetMethodDefinition((MethodDefinitionHandle)constructorHandle).GetDeclaringType()),
        _ => constructorHandle.Kind.ToString()
    };
}

static string FormatType(MetadataReader reader, EntityHandle handle)
{
    return handle.Kind switch
    {
        HandleKind.TypeDefinition => FormatTypeDefinition(reader, (TypeDefinitionHandle)handle),
        HandleKind.TypeReference => FormatTypeReference(reader, (TypeReferenceHandle)handle),
        HandleKind.TypeSpecification => "<type-spec>",
        _ => handle.Kind.ToString()
    };
}

static string FormatTypeDefinition(MetadataReader reader, TypeDefinitionHandle handle)
{
    var type = reader.GetTypeDefinition(handle);
    var ns = reader.GetString(type.Namespace);
    var name = reader.GetString(type.Name);
    return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
}

static string FormatTypeReference(MetadataReader reader, TypeReferenceHandle handle)
{
    var type = reader.GetTypeReference(handle);
    var ns = reader.GetString(type.Namespace);
    var name = reader.GetString(type.Name);
    return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
}

sealed class SignatureTypeProvider : ISignatureTypeProvider<string, object?>
{
    private readonly MetadataReader _reader;

    public SignatureTypeProvider(MetadataReader reader)
    {
        _reader = reader;
    }

    public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[]";
    public string GetByReferenceType(string elementType) => $"{elementType}&";
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
    public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => $"{genericType}<{string.Join(", ", typeArguments)}>";
    public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";
    public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";
    public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
    public string GetPinnedType(string elementType) => elementType;
    public string GetPointerType(string elementType) => $"{elementType}*";
    public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
    public string GetSZArrayType(string elementType) => $"{elementType}[]";
    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var type = reader.GetTypeDefinition(handle);
        var ns = reader.GetString(type.Namespace);
        var name = reader.GetString(type.Name);
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var type = reader.GetTypeReference(handle);
        var ns = reader.GetString(type.Namespace);
        var name = reader.GetString(type.Name);
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }
    public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
    {
        return reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}
