using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Misuzu.Server.Handlers;

public static class MessageCopy
{
    public static T ByName<T>(IMessage source, T target) where T : IMessage
    {
        foreach (var field in target.Descriptor.Fields.InDeclarationOrder())
        {
            var from = source.Descriptor.FindFieldByName(field.Name);
            if (from is null || from.IsRepeated != field.IsRepeated || from.FieldType != field.FieldType)
            {
                continue;
            }
            var value = from.Accessor.GetValue(source);
            if (field.IsRepeated)
            {
                var list = (System.Collections.IList)field.Accessor.GetValue(target);
                foreach (var item in (System.Collections.IEnumerable)value)
                {
                    list.Add(field.FieldType == FieldType.Message ? Convert((IMessage)item, field.MessageType) : item);
                }
            }
            else if (field.FieldType == FieldType.Message)
            {
                if (from.Accessor.HasValue(source))
                {
                    field.Accessor.SetValue(target, Convert((IMessage)value, field.MessageType));
                }
            }
            else
            {
                field.Accessor.SetValue(target, value);
            }
        }
        return target;
    }

    public static IMessage Convert(IMessage value, MessageDescriptor type)
    {
        return type.Parser.ParseFrom(value.ToByteString());
    }
}
