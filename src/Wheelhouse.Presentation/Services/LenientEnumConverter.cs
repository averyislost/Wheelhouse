using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wheelhouse.Presentation.Services;

/// <summary>For an optional choice in the settings file: saved by name, and read by name (in any case) or number, as the
/// usual enum converter does. A value this version doesn't know (a hand-edited file, or a newer version's) is read as
/// "not set"; the usual converter would throw, and then all the settings would be lost.</summary>
internal sealed class LenientEnumConverter<T> : JsonConverter<T?> where T : struct, Enum
{
    public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        T? value = reader.TokenType switch
        {
            JsonTokenType.String when Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var named) => named,
            JsonTokenType.Number when reader.TryGetInt32(out var number) => (T)Enum.ToObject(typeof(T), number),
            _ => null,
        };
        reader.Skip();   // an object or a list: past all of it
        return value is { } v && Enum.IsDefined(v) ? v : null;
    }

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value is { } v) writer.WriteStringValue(v.ToString());
        else writer.WriteNullValue();
    }
}
