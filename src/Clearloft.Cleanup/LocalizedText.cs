using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clearloft.Cleanup;

/// <summary>
/// A text in one or more languages. In JSON it is either a plain string, or an object keyed by
/// culture name: { "en": "...", "es": "...", "pt": "..." }.
/// </summary>
[JsonConverter(typeof(LocalizedTextJsonConverter))]
public sealed class LocalizedText
{
    private const string Fallback = "en";
    private readonly Dictionary<string, string> _values;

    public LocalizedText(string text)
    {
        _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [string.Empty] = text };
    }

    public LocalizedText(IReadOnlyDictionary<string, string> byCulture)
    {
        _values = new Dictionary<string, string>(byCulture, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsEmpty => _values.Values.All(string.IsNullOrWhiteSpace);

    public IReadOnlyCollection<string> Cultures => _values.Keys;

    /// <summary>Picks the text for the culture, then its parents (pt-PT, pt), then English, then any.</summary>
    public string Resolve(CultureInfo? culture = null)
    {
        for (CultureInfo c = culture ?? CultureInfo.CurrentUICulture; !string.IsNullOrEmpty(c.Name); c = c.Parent)
        {
            if (_values.TryGetValue(c.Name, out string? value))
            {
                return value;
            }
        }

        if (_values.TryGetValue(Fallback, out string? english))
        {
            return english;
        }

        return _values.Values.FirstOrDefault() ?? string.Empty;
    }

    public override string ToString() => Resolve();

    public static implicit operator LocalizedText(string text) => new(text);
}

public sealed class LocalizedTextJsonConverter : JsonConverter<LocalizedText>
{
    public override LocalizedText Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new LocalizedText(reader.GetString() ?? string.Empty);
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("A localized text must be a string or an object of culture → text.");
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("Expected a culture name.");
            }

            string culture = reader.GetString()!;
            reader.Read();
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"The text for '{culture}' must be a string.");
            }

            values[culture] = reader.GetString()!;
        }

        return new LocalizedText(values);
    }

    public override void Write(Utf8JsonWriter writer, LocalizedText value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Resolve(CultureInfo.InvariantCulture));
    }
}
