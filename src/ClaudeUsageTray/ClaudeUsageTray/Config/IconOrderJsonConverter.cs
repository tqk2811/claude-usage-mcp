using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeUsageTray.Config;

/// <summary>
/// Reads <see cref="Models.ConfigData.IconOrder"/> from an array of strings or from the single string of the old
/// <c>IconOrder</c> enum (<c>"WeeklyFirst"</c>); other values are skipped. <see cref="AppConfig"/> normalises the result.
/// </summary>
public sealed class IconOrderJsonConverter : JsonConverter<string[]>
{
    public override string[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return [reader.GetString()!];
            case JsonTokenType.StartArray:
                List<string> names = [];
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (reader.TokenType == JsonTokenType.String)
                        names.Add(reader.GetString()!);
                    else
                        reader.Skip();
                }
                return names.ToArray();
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, string[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (string name in value)
            writer.WriteStringValue(name);
        writer.WriteEndArray();
    }
}
