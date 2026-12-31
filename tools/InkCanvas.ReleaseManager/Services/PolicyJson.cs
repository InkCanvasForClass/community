using System;
using System.Globalization;
using Ink_Canvas.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace InkCanvas.ReleaseManager.Services
{
    internal static class PolicyJson
    {
        internal static readonly JsonSerializerSettings SerializerSettings = CreateSettings();

        internal static string Serialize(UpdatePolicyDocument document)
        {
            return JsonConvert.SerializeObject(document, Formatting.Indented, SerializerSettings) + "\n";
        }

        internal static UpdatePolicyDocument Deserialize(string json)
        {
            return JsonConvert.DeserializeObject<UpdatePolicyDocument>(json, SerializerSettings);
        }

        private static JsonSerializerSettings CreateSettings()
        {
            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                NullValueHandling = NullValueHandling.Ignore,
                DateParseHandling = DateParseHandling.None,
                Culture = CultureInfo.InvariantCulture
            };
            settings.Converters.Add(new UtcDateTimeOffsetConverter());
            return settings;
        }

        private sealed class UtcDateTimeOffsetConverter : JsonConverter
        {
            public override bool CanConvert(Type objectType)
            {
                return objectType == typeof(DateTimeOffset) ||
                       objectType == typeof(DateTimeOffset?);
            }

            public override object ReadJson(
                JsonReader reader,
                Type objectType,
                object existingValue,
                JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null)
                    return null;
                string text = reader.Value?.ToString();
                if (!DateTimeOffset.TryParse(
                        text,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                        out DateTimeOffset value))
                {
                    throw new JsonSerializationException("Invalid date-time value: " + text);
                }
                return value.ToUniversalTime();
            }

            public override void WriteJson(
                JsonWriter writer,
                object value,
                JsonSerializer serializer)
            {
                if (value == null)
                {
                    writer.WriteNull();
                    return;
                }

                DateTimeOffset dateTime = (DateTimeOffset)value;
                writer.WriteValue(
                    dateTime.ToUniversalTime().ToString(
                        "yyyy-MM-dd'T'HH:mm:ss'Z'",
                        CultureInfo.InvariantCulture));
            }
        }
    }
}
