using Newtonsoft.Json;

[JsonObject(MemberSerialization.OptIn)]
public class CustomBaseStatValues
{
    [JsonProperty] public int blendshapes;
    [JsonProperty] public int polygons;
    [JsonProperty] public int materials;
    [JsonProperty] public long downloadBytes;
    [JsonProperty] public long ramBytes;
}

[JsonObject(MemberSerialization.OptIn)]
public class CustomBaseStats
{
    public const int CurrentSchemaVersion = 1;

    [JsonProperty] public int schemaVersion = CurrentSchemaVersion;
    [JsonProperty] public CustomBaseStatValues original;
    [JsonProperty] public CustomBaseStatValues custom;
    [JsonProperty] public CustomBaseStatValues delta;

    public static CustomBaseStats FromComparison(CustomBaseStatValues original, CustomBaseStatValues custom)
    {
        var orig = original ?? new CustomBaseStatValues();
        var cust = custom ?? new CustomBaseStatValues();
        return new CustomBaseStats
        {
            schemaVersion = CurrentSchemaVersion,
            original = orig,
            custom = cust,
            delta = new CustomBaseStatValues
            {
                blendshapes = cust.blendshapes - orig.blendshapes,
                polygons = cust.polygons - orig.polygons,
                materials = cust.materials - orig.materials,
                downloadBytes = cust.downloadBytes - orig.downloadBytes,
                ramBytes = cust.ramBytes - orig.ramBytes
            }
        };
    }
}
