using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace UABEAndroid
{
    public record GameField(string Name, string Type, bool IsStatic);

    public record GameClass(string Namespace, string Name, string? BaseType, List<GameField> Fields, List<string> Methods)
    {
        public string FullName => Namespace.Length > 0 ? Namespace + "." + Name : Name;
    }

    // Lê as DLL "vazias" geradas a partir do IL2CPP (Cpp2IL / Il2CppDumper): só têm nomes de classes,
    // campos e métodos, sem código. Serve para saber como o jogo chama as coisas.
    public sealed class GameAssembly
    {
        public string Name { get; private set; } = "";
        public List<GameClass> Classes { get; } = new List<GameClass>();

        public static GameAssembly Load(string path)
        {
            using FileStream stream = File.OpenRead(path);
            using PEReader pe = new PEReader(stream);
            if (!pe.HasMetadata)
                throw new InvalidDataException("Isto não é uma DLL .NET.");

            MetadataReader reader = pe.GetMetadataReader();
            TypeNames names = new TypeNames();
            GameAssembly assembly = new GameAssembly { Name = Path.GetFileName(path) };

            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(handle);
                string name = reader.GetString(type.Name);
                if (name == "<Module>")
                    continue;

                string? baseType = null;
                if (!type.BaseType.IsNil)
                    baseType = BaseName(reader, type.BaseType);

                List<GameField> fields = new List<GameField>();
                foreach (FieldDefinitionHandle fh in type.GetFields())
                {
                    FieldDefinition field = reader.GetFieldDefinition(fh);
                    string typeName;
                    try
                    {
                        typeName = field.DecodeSignature(names, null);
                    }
                    catch
                    {
                        typeName = "?";
                    }
                    fields.Add(new GameField(reader.GetString(field.Name), typeName,
                                             (field.Attributes & System.Reflection.FieldAttributes.Static) != 0));
                }

                List<string> methods = type.GetMethods()
                    .Select(m => reader.GetString(reader.GetMethodDefinition(m).Name))
                    .Where(m => m != ".ctor" && m != ".cctor")
                    .ToList();

                TypeDefinitionHandle declaring = type.GetDeclaringType();
                string ns = reader.GetString(type.Namespace);
                if (!declaring.IsNil)
                    name = reader.GetString(reader.GetTypeDefinition(declaring).Name) + "." + name;

                assembly.Classes.Add(new GameClass(ns, name, baseType, fields, methods));
            }

            assembly.Classes.Sort((a, b) => string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));
            return assembly;
        }

        private static string BaseName(MetadataReader reader, EntityHandle handle)
        {
            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition:
                    return reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Name);
                case HandleKind.TypeReference:
                    return reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Name);
                default:
                    return "?";
            }
        }

        // classes cujo nome, campo ou método contém o texto
        public List<GameClass> Search(string text)
        {
            if (text.Length == 0)
                return Classes;
            return Classes.Where(c =>
                c.FullName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                c.Fields.Any(f => f.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                c.Methods.Any(m => m.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        private sealed class TypeNames : ISignatureTypeProvider<string, object?>
        {
            public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
            {
                PrimitiveTypeCode.Boolean => "bool",
                PrimitiveTypeCode.Byte => "byte",
                PrimitiveTypeCode.SByte => "sbyte",
                PrimitiveTypeCode.Char => "char",
                PrimitiveTypeCode.Int16 => "short",
                PrimitiveTypeCode.UInt16 => "ushort",
                PrimitiveTypeCode.Int32 => "int",
                PrimitiveTypeCode.UInt32 => "uint",
                PrimitiveTypeCode.Int64 => "long",
                PrimitiveTypeCode.UInt64 => "ulong",
                PrimitiveTypeCode.Single => "float",
                PrimitiveTypeCode.Double => "double",
                PrimitiveTypeCode.String => "string",
                PrimitiveTypeCode.Object => "object",
                PrimitiveTypeCode.IntPtr => "IntPtr",
                PrimitiveTypeCode.UIntPtr => "UIntPtr",
                PrimitiveTypeCode.Void => "void",
                _ => typeCode.ToString()
            };

            public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
                reader.GetString(reader.GetTypeDefinition(handle).Name);

            public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
                reader.GetString(reader.GetTypeReference(handle).Name);

            public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte rawTypeKind) =>
                reader.GetTypeSpecification(handle).DecodeSignature(this, context);

            public string GetSZArrayType(string elementType) => elementType + "[]";
            public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', shape.Rank - 1) + "]";
            public string GetByReferenceType(string elementType) => "ref " + elementType;
            public string GetPointerType(string elementType) => elementType + "*";
            public string GetPinnedType(string elementType) => elementType;
            public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
            public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
            public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
            public string GetGenericTypeParameter(object? context, int index) => "T" + index;

            public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
            {
                int tick = genericType.IndexOf('`');
                string name = tick >= 0 ? genericType.Substring(0, tick) : genericType;
                return name + "<" + string.Join(", ", typeArguments) + ">";
            }
        }
    }
}
