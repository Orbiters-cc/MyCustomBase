using Newtonsoft.Json;

[JsonObject(MemberSerialization.OptIn)]
public class CustomBaseStatValues
{
    [JsonProperty] public int blendshapes;
    [JsonProperty] public int polygons;
    [JsonProperty] public int materials;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public long? downloadBytes;
    [JsonProperty] public long ramBytes;
}

[JsonObject(MemberSerialization.OptIn)]
public class CustomBaseStats
{
    public const int CurrentSchemaVersion = 1;

    [JsonProperty] public int schemaVersion = CurrentSchemaVersion;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string sourceVersionKey;
    [JsonProperty] public CustomBaseStatValues original;
    [JsonProperty] public CustomBaseStatValues custom;
    [JsonProperty] public CustomBaseStatValues delta;

    public static CustomBaseStats FromComparison(CustomBaseStatValues original, CustomBaseStatValues custom, string sourceVersionKey = null)
    {
        var orig = Clone(original);
        var cust = Clone(custom);
        bool hasDownload = orig.downloadBytes.HasValue && cust.downloadBytes.HasValue;
        if (!hasDownload)
        {
            orig.downloadBytes = null;
            cust.downloadBytes = null;
        }
        return new CustomBaseStats
        {
            schemaVersion = CurrentSchemaVersion,
            sourceVersionKey = string.IsNullOrWhiteSpace(sourceVersionKey) ? null : sourceVersionKey.Trim(),
            original = orig,
            custom = cust,
            delta = new CustomBaseStatValues
            {
                blendshapes = cust.blendshapes - orig.blendshapes,
                polygons = cust.polygons - orig.polygons,
                materials = cust.materials - orig.materials,
                downloadBytes = hasDownload ? cust.downloadBytes.Value - orig.downloadBytes.Value : (long?)null,
                ramBytes = cust.ramBytes - orig.ramBytes
            }
        };
    }

    private static CustomBaseStatValues Clone(CustomBaseStatValues src)
    {
        if (src == null) return new CustomBaseStatValues();
        return new CustomBaseStatValues
        {
            blendshapes = src.blendshapes,
            polygons = src.polygons,
            materials = src.materials,
            downloadBytes = src.downloadBytes,
            ramBytes = src.ramBytes
        };
    }
}
