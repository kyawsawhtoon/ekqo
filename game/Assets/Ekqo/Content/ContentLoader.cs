using Ekqo.Core.Content;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Ekqo.Content
{
    /// <summary>Reads a compiled bundle (build/content/&lt;edition&gt;/bundle.json) into the Core models.</summary>
    public static class ContentLoader
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver
            {
                // JSON is snake_case; dictionary keys (step ids, slot names) are kept as written.
                NamingStrategy = new SnakeCaseNamingStrategy { ProcessDictionaryKeys = false },
            },
            MissingMemberHandling = MissingMemberHandling.Ignore,
            NullValueHandling = NullValueHandling.Ignore,
        };

        public static Bundle Parse(string json)
        {
            var bundle = JsonConvert.DeserializeObject<Bundle>(json, Settings);
            // A name kept by gender (the parent: မေမေ / ဖေဖေ) becomes one name. Until the profile
            // asks, the parent is Mom (Chapter 1 test, 7 Dec).
            var names = bundle?.Edition?.Edition?.Names;
            if (names != null)
                foreach (var n in names.Values)
                    if (n?.Text is JObject byGender)
                        n.Text = (string)(byGender["female"] ?? byGender["male"]);
            return bundle;
        }
    }
}
