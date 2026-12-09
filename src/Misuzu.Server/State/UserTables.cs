using System.Collections;
using System.Globalization;
using Campus.Common.Proto.Client.Api.Common;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using TransactionOptions = Campus.Common.Proto.Client.Transaction.Common.OptionsExtensions;

namespace Misuzu.Server.State;

public sealed class UserTable
{
    internal UserTable(FieldDescriptor field)
    {
        Field = field;
        RowType = field.MessageType;
        Keys = RowType.Fields.InFieldNumberOrder()
            .Where(f => f.GetOptions()?.GetExtension(TransactionOptions.Pk) == true)
            .ToList();
        if (IsList && Keys.Count == 0)
        {
            throw new InvalidOperationException($"{Name} is a list table without primary key fields");
        }
    }

    public FieldDescriptor Field { get; }

    public string Name => Field.Name;

    public bool IsList => Field.IsRepeated;

    public MessageDescriptor RowType { get; }

    public IReadOnlyList<FieldDescriptor> Keys { get; }

    public string KeyOf(IMessage row)
    {
        return IsList ? UserTables.Key(Keys.Select(k => k.Accessor.GetValue(row))) : "";
    }

    public IMessage KeyOnly(IMessage row)
    {
        var copy = (IMessage)Activator.CreateInstance(RowType.ClrType)!;
        foreach (var key in Keys)
        {
            key.Accessor.SetValue(copy, key.Accessor.GetValue(row));
        }
        return copy;
    }

    public IMessage Parse(byte[] data)
    {
        return RowType.Parser.ParseFrom(data);
    }

    public void AddTo(UserData data, IMessage row)
    {
        if (IsList)
        {
            ((IList)Field.Accessor.GetValue(data)).Add(row);
        }
        else
        {
            Field.Accessor.SetValue(data, row);
        }
    }

    public IEnumerable<IMessage> RowsOf(UserData data)
    {
        if (IsList)
        {
            return ((IList)Field.Accessor.GetValue(data)).Cast<IMessage>();
        }
        return Field.Accessor.GetValue(data) is IMessage single ? [single] : [];
    }
}

public static class UserTables
{
    private static readonly Dictionary<Type, UserTable> ByType = [];
    private static readonly Dictionary<string, UserTable> ByName = new(StringComparer.Ordinal);

    static UserTables()
    {
        foreach (var field in UserData.Descriptor.Fields.InFieldNumberOrder())
        {
            var table = new UserTable(field);
            if (!ByType.TryAdd(table.RowType.ClrType, table))
            {
                throw new InvalidOperationException($"{table.RowType.Name} appears in more than one user table");
            }
            ByName[table.Name] = table;
        }
        All = [.. ByName.Values];
    }

    public static IReadOnlyList<UserTable> All { get; }

    public static UserTable For<T>() where T : IMessage
    {
        return ByType.TryGetValue(typeof(T), out var table)
            ? table
            : throw new InvalidOperationException($"{typeof(T).Name} is not a user table row");
    }

    public static UserTable? FindByName(string name)
    {
        return ByName.GetValueOrDefault(name);
    }

    public static string Key(IEnumerable<object?> parts)
    {
        return string.Join('\u001f', parts.Select(Part));
    }

    private static string Part(object? value)
    {
        return value switch
        {
            null => "",
            string text => text,
            Enum number => Convert.ToInt64(number, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
    }
}
