using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HideoutExtensions
{
    /// <summary>The mod's JSON, read and written so files from the SPT 4 versions (made with Newtonsoft.Json) still load.</summary>
    internal static class Json
    {
        private static readonly JsonSerializerOptions compact = Options(false), indented = Options(true);

        public static string Write(object value, bool indent = false) => JsonSerializer.Serialize(value, indent ? indented : compact);

        // Nothing in it (an empty file): the default, as Newtonsoft gave.
        public static T Read<T>(string text) => string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<T>(text, compact);

        private static JsonSerializerOptions Options(bool indent) => new JsonSerializerOptions
        {
            WriteIndented = indent,
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
    }
}
