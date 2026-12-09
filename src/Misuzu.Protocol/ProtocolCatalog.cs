using System.Reflection;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Misuzu.Protocol;

public sealed class ProtocolCatalog
{
    private readonly Dictionary<string, MethodDescriptor> _methods = new(StringComparer.Ordinal);

    public ProtocolCatalog()
    {
        Files = typeof(ProtocolCatalog).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal))
            .Select(t => t.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)?.GetValue(null))
            .OfType<FileDescriptor>()
            .ToList();

        foreach (var service in Files.SelectMany(f => f.Services))
        {
            foreach (var method in service.Methods)
            {
                _methods[$"/{service.FullName}/{method.Name}"] = method;
            }
        }

        Formatter = new JsonFormatter(JsonFormatter.Settings.Default
            .WithFormatDefaultValues(false)
            .WithTypeRegistry(TypeRegistry.FromFiles(Files.ToArray())));
    }

    public IReadOnlyList<FileDescriptor> Files { get; }

    public int MethodCount => _methods.Count;

    public JsonFormatter Formatter { get; }

    public MethodDescriptor? FindMethod(string path)
    {
        return _methods.GetValueOrDefault(path);
    }

    public IMessage Parse(MessageDescriptor descriptor, byte[] protobuf)
    {
        return descriptor.Parser.ParseFrom(protobuf);
    }
}
