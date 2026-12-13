#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using MCBEditorUtils;

public class MaterialService
{
    private readonly Transform avatarRoot;
    
    // Static list of supported shaders

    private static readonly List<string> SupportedShaders = new List<string>
    {
        "Standard",
        "Poiyomi Toon",
        "Poiyomi Pro",
        "Mochie/Uber",
        "Mochie/Standard",
        "VRChat/Mobile/Standard Lite",
        "VRChat/Mobile/Toon Standard",
    };

    private static readonly string[] DetailNormalKeywordCandidates =
    {
        "_DETAIL_NORMAL_ON",
        "_DETAIL_NORMALMAP_ON",
        "_DETAIL_NORMALMAP",
        "_DETAILNORMALMAP",
        "_DetailNormalMap",
        "_DETAIL_MULX2",
        "DETAIL_NORMALS",
        "POI_DETAIL_NORMALS_ON",
        "_DETAIL",
        "USE_DETAIL_MAPS",
        "USE_NORMAL_MAPS",
        "_NORMALMAP",
        "USE_DETAIL_MAPS",
        "USE_NORMAL_MAPS",
        "DETAIL_NORMALS_ON",
        "_DetailEnabled"
    };

    private static readonly string[] DetailNormalToggleProperties =
    {
        "_UseDetailNormalMap",
        "_DetailNormalToggle",
        "_DetailNormalEnable",
        "_DetailNormalEnabled",
        "_DetailNormalsEnable",
        "_DetailNormalsEnabled",
        "_EnableDetailNormal",
        "_EnableDetailNormals",
        "_EnableDetailNormalMap",
        "_DetailNormal",
        "_DetailNormals",
        "_DetailNormToggle",
        "_DetailNormEnabled",
        "_DetailNormalsToggle",
        "_DetailNormalsToggleOn",
        "_N_DETAIL_ENABLE",
        "USE_DETAIL_MAPS",
        "USE_NORMAL_MAPS",
        "_NORMALMAP",
        "USE_DETAIL_MAPS",
        "USE_NORMAL_MAPS",
        "DETAIL_NORMALS_ON",
        "_DetailEnabled"
    };

    // Keywords and toggles that also switch the main normal map on: kept while the material has its own normal map.
    private static readonly string[] MainNormalFeatures = { "_NORMALMAP", "USE_NORMAL_MAPS" };
    private static readonly string[] MainNormalTextureProperties = { "_BumpMap", "_NormalMap", "_MainNormalMap" };
    // Material tag listing the keywords ("kw:") and toggles ("prop:") MCB switched on for custom veins: only those are
    // switched off again when the veins are removed.
    internal const string EnabledDetailFeaturesTag = "MCBDetailNormalFeatures";
    // Material tag with the content hash of the veins texture MCB set: a copy of that texture is still MCB's veins.
    internal const string AppliedVeinsTag = "MCBAppliedVeins";
    // Material tag with what the veins changed, as it was before the first install that put veins on it (JSON).
    internal const string VeinsBeforeTag = "MCBVeinsBefore";

    [Serializable]
    private sealed class VeinsBefore
    {
        public List<string> textures = new List<string>();
        public List<string> textureGuids = new List<string>();
        public List<long> textureIds = new List<long>();
        public List<string> floats = new List<string>();
        public List<float> values = new List<float>();
        public List<string> keywords = new List<string>();
        public string features, applied;
        // As the editor serializes them: the keyword lists and each veins texture slot (a missing texture keeps its file
        // id and GUID there, which the Material API cannot assign).
        public string validKeywords, invalidKeywords;
        public List<string> textureSlots = new List<string>();
    }

    private static Newtonsoft.Json.Linq.JObject SerializedFields(Material material)
    {
        try { return Newtonsoft.Json.Linq.JObject.Parse(EditorJsonUtility.ToJson(material))["Material"] as Newtonsoft.Json.Linq.JObject; }
        catch (Exception) { return null; }
    }

    private static Newtonsoft.Json.Linq.JArray TextureSlots(Newtonsoft.Json.Linq.JObject fields) =>
        fields?["m_SavedProperties"]?["m_TexEnvs"] as Newtonsoft.Json.Linq.JArray;

    // Before the first edit veins make on a material: the values they change, kept on the material itself (it is
    // shared by every avatar that uses it) and on each installed avatar's MyCustomBase. Material files are only ever
    // written by Unity, through the Material API.
    private static void RecordVeinsBefore(Material material)
    {
        if (material == null || material.GetTag(VeinsBeforeTag, false, string.Empty).Length > 0) return;
        var before = new VeinsBefore
        {
            keywords = material.shaderKeywords.ToList(),
            features = material.GetTag(EnabledDetailFeaturesTag, false, string.Empty),
            applied = material.GetTag(AppliedVeinsTag, false, string.Empty)
        };
        foreach (string property in DetailNormalTextureProperties.Where(material.HasProperty))
        {
            var texture = material.GetTexture(property);
            string guid = ""; long id = 0;
            if (texture != null) AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out guid, out id);
            before.textures.Add(property); before.textureGuids.Add(guid ?? ""); before.textureIds.Add(id);
        }
        foreach (string property in DetailNormalStrengthProperties.Concat(DetailNormalToggleProperties).Distinct().Where(material.HasProperty))
        {
            before.floats.Add(property); before.values.Add(material.GetFloat(property));
        }
        var fields = SerializedFields(material);
        if (fields != null)
        {
            before.validKeywords = fields["m_ValidKeywords"]?.ToString(Newtonsoft.Json.Formatting.None);
            before.invalidKeywords = fields["m_InvalidKeywords"]?.ToString(Newtonsoft.Json.Formatting.None);
            foreach (var slot in TextureSlots(fields) ?? new Newtonsoft.Json.Linq.JArray())
                if (DetailNormalTextureProperties.Contains((string)slot["first"])) before.textureSlots.Add(slot.ToString(Newtonsoft.Json.Formatting.None));
        }
        material.SetOverrideTag(VeinsBeforeTag, JsonUtility.ToJson(before));
    }

    /// <summary>Whether the material holds MCB's record of its values from before a version's veins.</summary>
    public static bool HasVeinsRecord(Material material) => material != null && material.GetTag(VeinsBeforeTag, false, string.Empty).Length > 0;

    /// <summary>
    /// Puts back exactly what custom veins changed on the material (textures, strengths, toggles, keywords, MCB's tags),
    /// as it was before the first install that put veins on it.
    /// </summary>
    public static bool RestoreVeinsBefore(Material material) => RestoreVeinsBefore(material, null);

    /// <summary>The record kept on the material (<paramref name="record"/> when the material lost it but still has veins).</summary>
    public static string VeinsRecord(Material material) => material == null ? "" : material.GetTag(VeinsBeforeTag, false, string.Empty);

    public static bool RestoreVeinsBefore(Material material, string record)
    {
        if (material == null) return false;
        string json = HasVeinsRecord(material) ? VeinsRecord(material) : HasVersionVeins(material) ? record : null;
        if (string.IsNullOrEmpty(json)) return false;
        var before = JsonUtility.FromJson<VeinsBefore>(json);
        Undo.RecordObject(material, "MCB Restore Material");
        // Only the keywords veins switch go back to the record: one the person switched since (a feature of their own
        // turned on or off after the install) stays as it is now.
        var keywords = KeywordsBeforeVeins(material, before.keywords);
        for (int i = 0; i < before.textures.Count; i++)
        {
            Texture texture = null;
            if (!string.IsNullOrEmpty(before.textureGuids[i]))
            {
                string path = AssetDatabase.GUIDToAssetPath(before.textureGuids[i]);
                texture = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Texture>().FirstOrDefault(t => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t, out _, out long id) && id == before.textureIds[i])
                          ?? AssetDatabase.LoadAssetAtPath<Texture>(path);
            }
            if (material.HasProperty(before.textures[i])) material.SetTexture(before.textures[i], texture);
        }
        for (int i = 0; i < before.floats.Count; i++)
            if (material.HasProperty(before.floats[i])) material.SetFloat(before.floats[i], before.values[i]);
        material.shaderKeywords = keywords;
        material.SetOverrideTag(EnabledDetailFeaturesTag, before.features ?? "");
        material.SetOverrideTag(AppliedVeinsTag, before.applied ?? "");
        material.SetOverrideTag(VeinsBeforeTag, "");
        // The exact keyword lists and texture slots as recorded (a missing texture included), through Unity's serialization.
        var fields = SerializedFields(material);
        var slots = TextureSlots(fields);
        if (fields != null && slots != null && before.textureSlots.Count > 0)
        {
            foreach (string recorded in before.textureSlots ?? new List<string>())
            {
                var slot = Newtonsoft.Json.Linq.JObject.Parse(recorded);
                var current = slots.FirstOrDefault(s => (string)s["first"] == (string)slot["first"]);
                if (current != null) current.Replace(slot);
            }
            var part = new Newtonsoft.Json.Linq.JObject { ["m_SavedProperties"] = fields["m_SavedProperties"] };
            // The JSON names a texture that is no asset (made in memory) as nothing: every other texture is kept as it is now,
            // or the material's own normal map went missing and its shader switched the normal map off.
            var kept = material.GetTexturePropertyNames().Where(p => !before.textures.Contains(p)).Select(p => (p, material.GetTexture(p))).ToList();
            EditorJsonUtility.FromJsonOverwrite(new Newtonsoft.Json.Linq.JObject { ["Material"] = part }.ToString(Newtonsoft.Json.Formatting.None), material);
            foreach (var (property, texture) in kept)
                if (material.GetTexture(property) != texture) material.SetTexture(property, texture);
            material.shaderKeywords = keywords;
        }
        EditorUtility.SetDirty(material);
        if (EditorUtility.IsPersistent(material)) AssetDatabase.SaveAssetIfDirty(material);
        return true;
    }

    /// <summary>
    /// The material's keywords with those custom veins switch (detail normal keywords, the shader's detail toggles' own)
    /// as they were in <paramref name="recorded"/>, every other keyword as it is now.
    /// </summary>
    internal static string[] KeywordsBeforeVeins(Material material, IEnumerable<string> recorded)
    {
        var veins = new HashSet<string>(DetailNormalKeywordCandidates.Concat(DetailNormalToggleKeywords(material.shader)), StringComparer.Ordinal);
        var before = (recorded ?? Enumerable.Empty<string>()).ToList();
        return material.shaderKeywords.Where(k => !veins.Contains(k)).Concat(before.Where(veins.Contains)).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>The materials of this service's edits that carry a veins record.</summary>
    public IEnumerable<Material> RecordedVeinMaterials() => touchedMaterials.Where(HasVeinsRecord);

    private static readonly string[] DetailNormalStrengthProperties =
    {
        "_DetailNormalMapScale",
        "_DetailNormalStrength",
        "_DetailNormalsStrength",
        "_DetailNormalsIntensity",
        "_DetailNormalFactor",
        "_DetailNormalMultiplier",
        "_DetailBumpScale",
        "_DetailBumpStrength",
        "_DetailBumpIntensity",
        "_DetailNormalPower",
        "_DetailNormalWeight"
    };

    private static readonly string[] DetailNormalTextureProperties =
    {
        "_DetailNormalMap",
        "_DetailNormalsTex",
        "_DetailBumpMap",
        "_DetailNormalTex"
    };

    private const string LightingModeProperty = "_LightingMode";
    private static readonly string[] LightingModeKeywords =
    {
        "_LIGHTINGMODE_TEXTURERAMP",
        "_LIGHTINGMODE_MULTILAYER_MATH",
        "_LIGHTINGMODE_WRAPPED",
        "_LIGHTINGMODE_SKIN",
        "_LIGHTINGMODE_SHADEMAP",
        "_LIGHTINGMODE_FLAT",
        "_LIGHTINGMODE_REALISTIC",
        "_LIGHTINGMODE_CLOTH",
        "_LIGHTINGMODE_SDF"
    };


    /// <summary>
    /// The material as it looks without a version's custom veins, for previews: a temporary copy (destroy it) when
    /// the material carries veins from an MCB version folder, else the material itself.
    /// </summary>
    public static Material WithoutVersionVeins(Material material)
    {
        if (material == null) return null;
        if (!HasVersionVeins(material)) return material;
        var copy = new Material(material) { name = material.name, hideFlags = HideFlags.HideAndDontSave };
        var service = new MaterialService(null);
        service.TrySetDetailNormalTexture(copy, null);
        service.ApplyDetailNormalOpacity(copy, 0f);
        service.DisableDetailNormalFeatures(copy);
        return copy;
    }

    /// <summary>Whether the material carries custom veins from an MCB version folder, or a copy of them.</summary>
    public static bool HasVersionVeins(Material material) => material != null && DetailNormalTextureProperties.Any(property =>
        material.HasProperty(property) && IsVersionVeinsTexture(material, material.GetTexture(property)));

    /// <summary>
    /// A version's veins texture: one in MCB's version folders, or a byte-identical copy of the veins MCB put on this material (other
    /// tools, such as My Avatar's texture optimization, copy textures into their own folders and keep the material's tags).
    /// A creator's own texture MCB never put on the material is not, even when a version ships the same bytes.
    /// </summary>
    private static bool IsVersionVeinsTexture(Material material, Texture texture)
    {
        if (texture == null) return false;
        string path = MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(texture));
        if (string.IsNullOrEmpty(path)) return false;
        // A downloaded or built version's own veins; anything else (a creator's source veins, also under Assets/MCB) only
        // when it is what MCB set on this material.
        if (path.StartsWith(MCBUtils.ASSET_VERSIONS_FOLDER + "/", StringComparison.OrdinalIgnoreCase)) return true;
        string applied = material.GetTag(AppliedVeinsTag, false, string.Empty);
        return applied.Length > 0 && FileHash(path) == applied;
    }

    // SHA-256 of a file, in base64 (the form the materials' tags already hold); null when it cannot be read (veins are then
    // not recognised by content, and apply or reset goes on).
    private static string FileHash(string unityPath)
    {
        try
        {
            string hash = ContentHash.Proof(unityPath);
            return hash == null ? null : Convert.ToBase64String(MCBHashing.FromHex(hash));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            MCBLogger.LogWarning($"[MaterialService] Could not read '{unityPath}' to compare it with custom veins: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Removes a version's custom veins from every material of the avatar's renderers, whichever slot holds it: the
    /// original base may order its materials differently from the version that added them.
    /// </summary>
    public bool RemoveVersionVeins()
    {
        bool removed = false;
        if (avatarRoot == null) return false;
        var done = new HashSet<Material>();
        foreach (var smr in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            foreach (var material in smr.sharedMaterials)
            {
                if (material == null || !done.Add(material) || !HasVersionVeins(material)) continue;
                PrepareMaterialEdit(smr, material, "MCB Remove Custom Veins");
                // A material recorded before its veins (every install records it) goes back exactly as it was: skipping
                // it left the veins of every material but a renderer's first on, the switch showing off.
                if (HasVeinsRecord(material))
                {
                    if (RestoreVeinsBefore(material)) removed = true;
                    continue;
                }
                TrySetDetailNormalTexture(material, null);
                ApplyDetailNormalOpacity(material, 0f);
                DisableDetailNormalFeatures(material);
                FinalizeMaterialEdit(smr, material);
                removed = true;
            }
        return removed;
    }

    private readonly HashSet<Material> touchedMaterials = new HashSet<Material>();

    /// <summary>
    /// Writes the materials this service edited, and only those. A material edit needs no reimport, so neither a
    /// project-wide SaveAssets nor a Refresh: each of those rewrote and reimported every dirty asset and took seconds.
    /// </summary>
    public void SaveTouchedMaterials()
    {
        foreach (var material in touchedMaterials)
            if (material != null && EditorUtility.IsPersistent(material)) AssetDatabase.SaveAssetIfDirty(material);
        touchedMaterials.Clear();
    }

    private static readonly HashSet<Material> pendingSaves = new HashSet<Material>();
    private static double pendingSaveTime;

    /// <summary>
    /// Like <see cref="SaveTouchedMaterials"/>, a moment later: the edit shows at once and large shader materials
    /// (Poiyomi writes thousands of properties) are written once even when the user toggles several times.
    /// </summary>
    public void SaveTouchedMaterialsSoon()
    {
        if (touchedMaterials.Count == 0) return;
        if (pendingSaves.Count == 0) EditorApplication.update += FlushPendingSaves;
        pendingSaves.UnionWith(touchedMaterials);
        touchedMaterials.Clear();
        pendingSaveTime = EditorApplication.timeSinceStartup + 1.5;
    }

    /// <summary>Writes pending material saves now (also before a build or when the editor quits).</summary>
    public static void FlushPendingSaves(bool force)
    {
        if (pendingSaves.Count == 0 || (!force && EditorApplication.timeSinceStartup < pendingSaveTime)) return;
        EditorApplication.update -= FlushPendingSaves;
        foreach (var material in pendingSaves)
            if (material != null && EditorUtility.IsPersistent(material)) AssetDatabase.SaveAssetIfDirty(material);
        pendingSaves.Clear();
    }

    private static void FlushPendingSaves() => FlushPendingSaves(false);

    [InitializeOnLoadMethod]
    private static void FlushPendingSavesOnQuit() => EditorApplication.quitting += () => FlushPendingSaves(true);

    /// <summary>One renderer per distinct first material: renderers sharing a material are edited once.</summary>
    public static List<SkinnedMeshRenderer> DistinctMaterialRenderers(IEnumerable<SkinnedMeshRenderer> renderers) =>
        (renderers ?? Enumerable.Empty<SkinnedMeshRenderer>()).Where(r => r != null && r.sharedMaterial != null)
            .GroupBy(r => r.sharedMaterial).Select(g => g.First()).ToList();

    public MaterialService(Transform avatarRoot)
    {
        this.avatarRoot = avatarRoot; 
    }

    /// <summary>
    /// Checks if a shader is supported
    /// </summary>
    public bool IsShaderSupported(string shaderName)
    {
        if (string.IsNullOrEmpty(shaderName))
            return false;

        // Check if the shader name contains any of the supported shader keywords
        string lowerShaderName = shaderName.ToLowerInvariant();
        
        // Check for Poiyomi variants (case-insensitive contains)
        if (lowerShaderName.Contains("poiyomi"))
            return true;
        
        // Check for Mochie variants (case-insensitive contains)
        if (lowerShaderName.Contains("mochie"))
            return true;
        
        // Check for VRChat variants (case-insensitive contains)
        if (lowerShaderName.Contains("vrchat"))
            return true;
        
        // Check for the unity Standard shader (use equals to avoid match with other shaders)
        if (lowerShaderName.Equals("standard"))
            return true;
        
        return false;
    }

    /// <summary>
    /// Attempts to retrieve the shared material assigned to the specified slot.
    /// </summary>
    public bool TryGetMaterial(string materialSlot, out Material material)
    {
        material = GetMaterialForSlot(materialSlot);
        return material != null;
    }

    /// <summary>
    /// Attempts to retrieve both the renderer and shared material for the specified slot.
    /// </summary>
    public bool TryGetMaterialWithRenderer(string materialSlot, out Material material, out SkinnedMeshRenderer smr)
    {
        smr = GetSkinnedMeshRendererForSlot(materialSlot);
        material = smr?.sharedMaterial;

        if (smr == null || material == null)
        {
            material = null;
            return false;
        }

        return true;
    }

    public List<SkinnedMeshRenderer> GetSkinnedMeshRenderersForFbxPaths(IEnumerable<string> targetFbxPaths)
    {
        if (avatarRoot == null)
        {
            MCBLogger.LogError("[MaterialService] Avatar root is null");
            return new List<SkinnedMeshRenderer>();
        }

        var normalizedTargetPaths = new HashSet<string>(
            (targetFbxPaths ?? Enumerable.Empty<string>())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(MCBUtils.ToUnityPath),
            StringComparer.OrdinalIgnoreCase);

        return avatarRoot
            .GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(renderer => renderer != null && renderer.sharedMesh != null)
            .Where(renderer =>
            {
                if (normalizedTargetPaths.Count == 0)
                {
                    return true;
                }

                string meshPath = MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(renderer.sharedMesh));
                return normalizedTargetPaths.Contains(meshPath);
            })
            .OrderBy(renderer => GetTransformPath(renderer.transform), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool TryGetMaterialWithRenderer(SkinnedMeshRenderer smr, out Material material)
    {
        material = smr?.sharedMaterial;
        return material != null;
    }

    /// <summary>
    /// Sets the detail normal map texture for the specified material slot
    /// </summary>
    public bool SetDetailNormalMap(string materialSlot, string filePath)
    {
        var smr = GetSkinnedMeshRendererForSlot(materialSlot);
        return SetDetailNormalMap(smr, filePath);
    }

    public bool SetDetailNormalMap(SkinnedMeshRenderer smr, string filePath, bool saveImmediately = true)
    {
        if (smr == null) return false;

        var material = smr.sharedMaterial;
        if (material == null)
        {
            MCBLogger.LogError($"[MaterialService] SkinnedMeshRenderer '{GetRendererLabel(smr)}' has no material assigned");
            return false;
        }

        if (!IsShaderSupported(material.shader.name))
        {
            MCBLogger.LogError($"[MaterialService] Shader '{material.shader.name}' is not supported");
            return false;
        }

        // A locked material draws only what it was locked with: the veins would be set and never show. MCB's window says
        // so and offers to unlock (WhyNoVeins).
        if (IsMaterialLocked(material))
        {
            MCBLogger.Log($"[MaterialService] Veins not set on '{GetRendererLabel(smr)}': its material '{material.name}' is locked.");
            return false;
        }

        // Load the texture from the file path
        Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(filePath);
        if (texture == null)
        {
            MCBLogger.LogError($"[MaterialService] Could not load texture from path: {filePath}");
            return false;
        }

        // Set the detail normal map property
        PrepareMaterialEdit(smr, material, "MCB Apply Detail Normal Map");
        RecordVeinsBefore(material);
        if (!TrySetDetailNormalTexture(material, texture))
        {
            MCBLogger.LogWarning($"[MaterialService] Skipped detail normal map for '{GetRendererLabel(smr)}' because material '{material.name}' has no supported detail normal texture property.");
            return false;
        }
        EnableDetailNormalFeatures(material);
        material.SetOverrideTag(AppliedVeinsTag, FileHash(filePath) ?? "");
        FinalizeMaterialEdit(smr, material);
        if (saveImmediately)
        {
            SaveTouchedMaterials();
        }
        
        MCBLogger.Log($"[MaterialService] Set detail normal map on {GetRendererLabel(smr)} material to: {filePath}");
        return true;
    }

    /// <summary>
    /// Sets the detail normal map opacity (scale) for the specified material slot
    /// </summary>
    public bool SetDetailNormalOpacity(string materialSlot, float opacity)
    {
        var smr = GetSkinnedMeshRendererForSlot(materialSlot);
        return SetDetailNormalOpacity(smr, opacity);
    }

    public bool SetDetailNormalOpacity(SkinnedMeshRenderer smr, float opacity, bool saveImmediately = true)
    {
        if (smr == null) return false;

        var material = smr.sharedMaterial;
        if (material == null)
        {
            MCBLogger.LogError($"[MaterialService] SkinnedMeshRenderer '{GetRendererLabel(smr)}' has no material assigned");
            return false;
        }

        if (!IsShaderSupported(material.shader.name))
        {
            MCBLogger.LogError($"[MaterialService] Shader '{material.shader.name}' is not supported");
            return false;
        }

        // Set the detail normal map scale property
        PrepareMaterialEdit(smr, material, "MCB Update Detail Normal Opacity");
        RecordVeinsBefore(material);
        EnableDetailNormalFeatures(material);
        ApplyDetailNormalOpacity(material, opacity);
        FinalizeMaterialEdit(smr, material);
        if (saveImmediately)
        {
            SaveTouchedMaterials();
        }
        
        MCBLogger.Log($"[MaterialService] Set detail normal map opacity on {GetRendererLabel(smr)} material to: {opacity}");
        return true;
    }

    /// <summary>
    /// Removes the detail normal map from the specified material slot
    /// </summary>
    public bool RemoveDetailNormalMap(string materialSlot)
    {
        var smr = GetSkinnedMeshRendererForSlot(materialSlot);
        return RemoveDetailNormalMap(smr);
    }

    public bool RemoveDetailNormalMap(SkinnedMeshRenderer smr, bool saveImmediately = true)
    {
        if (smr == null) return false;

        // Every apply and reset clears veins: a renderer without a material, or with a shader MCB never sets veins on (lilToon,
        // a missing shader), simply has none of MCB's to remove. A detail normal the user or another tool set is not MCB's either.
        var material = smr.sharedMaterial;
        if (material == null || !IsShaderSupported(material.shader.name) || !HasVersionVeins(material))
        {
            return false;
        }
        // Every install and every switch-on records the material from before the veins: switching them off puts exactly
        // that back (it found nothing to remove before, so the veins stayed and the switch said it failed).
        if (HasVeinsRecord(material))
        {
            PrepareMaterialEdit(smr, material, "MCB Remove Detail Normal Map");
            bool restored = RestoreVeinsBefore(material);
            if (restored) MCBLogger.Log($"[MaterialService] Put back {GetRendererLabel(smr)}'s material as it was before the veins");
            return restored;
        }

        // Remove the detail normal map by setting it to null
        PrepareMaterialEdit(smr, material, "MCB Remove Detail Normal Map");
        if (!TrySetDetailNormalTexture(material, null))
        {
            MCBLogger.LogError("[MaterialService] Unable to clear detail normal texture on material");
            return false;
        }
        ApplyDetailNormalOpacity(material, 0f);
        DisableDetailNormalFeatures(material);
        FinalizeMaterialEdit(smr, material);
        if (saveImmediately)
        {
            SaveTouchedMaterials();
        }
        
        MCBLogger.Log($"[MaterialService] Removed detail normal map from {GetRendererLabel(smr)} material");
        return true;
    }

    /// <summary>
    /// Checks whether a detail normal map texture is currently assigned on the specified material slot.
    /// </summary>
    public bool HasDetailNormalMap(string materialSlot)
    {
        return TryGetMaterial(materialSlot, out var material) && HasDetailNormalMap(material);
    }

    /// <summary>
    /// Checks whether a detail normal map texture is currently assigned on the provided material.
    /// </summary>
    public bool HasDetailNormalMap(Material material)
    {
        if (material == null)
        {
            return false;
        }

        foreach (var property in DetailNormalTextureProperties)
        {
            if (!material.HasProperty(property))
            {
                continue;
            }

            if (material.GetTexture(property) != null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Sets the lighting mode keyword enum to the provided value and refreshes the renderer.
    /// </summary>
    public bool SetLightingMode(string materialSlot, int lightingModeIndex)
    {
        var smr = GetSkinnedMeshRendererForSlot(materialSlot);
        if (smr == null)
        {
            return false;
        }

        return SetLightingMode(smr, lightingModeIndex); 
    }

    public bool SetLightingMode(SkinnedMeshRenderer smr, int lightingModeIndex)
    {
        if (smr == null)
        {
            return false;
        }

        var material = smr.sharedMaterial;
        if (material == null)
        {
            MCBLogger.LogError($"[MaterialService] SkinnedMeshRenderer '{GetRendererLabel(smr)}' has no material assigned");
            return false;
        }

        if (!material.HasProperty(LightingModeProperty))
        {
            MCBLogger.LogError($"[MaterialService] Material on '{GetRendererLabel(smr)}' does not expose property {LightingModeProperty}");
            return false;
        }

        lightingModeIndex = Mathf.Clamp(lightingModeIndex, 0, LightingModeKeywords.Length - 1);

        PrepareMaterialEdit(smr, material, "MCB Set Lighting Mode");

        material.SetFloat(LightingModeProperty, lightingModeIndex);
        ApplyLightingModeKeywords(material, lightingModeIndex);

        FinalizeMaterialEdit(smr, material);
        return true;
    }

    /// <summary>
    /// Gets the SkinnedMeshRenderer from the specified slot (e.g., "Body")
    /// </summary>
    private SkinnedMeshRenderer GetSkinnedMeshRendererForSlot(string materialSlot)
    {
        if (avatarRoot == null)
        {
            MCBLogger.LogError("[MaterialService] Avatar root is null");
            return null;
        }

        // Find the SkinnedMeshRenderer with the matching name
        var smr = MeshFinder.FindMeshPrioritizingRoot(avatarRoot, materialSlot);

        if (smr == null)
        {
            return null;
        }

        return smr;
    }

    /// <summary>
    /// Gets the material from the specified slot (e.g., "Body")
    /// </summary>
    private Material GetMaterialForSlot(string materialSlot)
    {
        var smr = GetSkinnedMeshRendererForSlot(materialSlot);
        if (smr == null) return null;

        // Get the shared material (the actual material asset, not an instance)
        if (smr.sharedMaterial == null)
        {
            MCBLogger.LogError($"[MaterialService] SkinnedMeshRenderer '{materialSlot}' has no material assigned");
            return null;
        }

        return smr.sharedMaterial;
    }

    private static string GetRendererLabel(SkinnedMeshRenderer renderer)
    {
        return renderer == null ? "Unknown" : GetTransformPath(renderer.transform);
    }

    private static string GetTransformPath(Transform transform)
    {
        if (transform == null)
        {
            return string.Empty;
        }

        var names = new Stack<string>();
        var current = transform;
        while (current != null)
        {
            names.Push(current.name);
            current = current.parent;
        }

        return string.Join("/", names);
    }

    private void EnableDetailNormalFeatures(Material material)
    {
        if (material == null)
        {
            return;
        }

        var enabled = new HashSet<string>(ReadEnabledDetailFeatures(material), StringComparer.Ordinal);
        var keywords = ResolveDetailNormalKeywords(material);
        if (keywords.Count == 0 && !DetailNormalToggleProperties.Any(material.HasProperty))
        {
            // Shaders that draw a detail normal map whenever it is set (Standard's is keyword-free too in some builds).
            MCBLogger.Log($"[MaterialService] Shader '{material.shader?.name}' declares no detail normal keyword or toggle: the veins texture alone has to show them.");
        }
        foreach (var (keyword, name) in keywords)
        {
            if (material.IsKeywordEnabled(keyword)) continue;
            material.SetKeyword(keyword, true);
            enabled.Add("kw:" + name);
        }

        foreach (var property in DetailNormalToggleProperties.Distinct())
        {
            if (material.HasProperty(property) && material.GetFloat(property) < 0.5f)
            {
                material.SetFloat(property, 1f);
                enabled.Add("prop:" + property);
            }
        }
        material.SetOverrideTag(EnabledDetailFeaturesTag, string.Join(" ", enabled.OrderBy(name => name, StringComparer.Ordinal)));
    }

    /// <summary>
    /// Switches off what <see cref="EnableDetailNormalFeatures"/> switched on, and nothing else: keywords the material
    /// already used stay, and so do the main normal map's while it has one. The material no longer records MCB's veins.
    /// </summary>
    private void DisableDetailNormalFeatures(Material material)
    {
        if (material == null)
        {
            return;
        }

        bool hasMainNormalMap = MainNormalTextureProperties.Any(property => material.HasProperty(property) && material.GetTexture(property) != null);
        var keywords = ResolveDetailNormalKeywords(material);
        foreach (string feature in ReadEnabledDetailFeatures(material))
        {
            string name = feature.Substring(feature.IndexOf(':') + 1);
            if (hasMainNormalMap && MainNormalFeatures.Contains(name)) continue;
            if (feature.StartsWith("kw:", StringComparison.Ordinal))
            {
                foreach (var (keyword, keywordName) in keywords)
                    if (keywordName == name) material.SetKeyword(keyword, false);
            }
            else if (material.HasProperty(name))
            {
                material.SetFloat(name, 0f);
            }
        }
        material.SetOverrideTag(EnabledDetailFeaturesTag, "");
        material.SetOverrideTag(AppliedVeinsTag, "");
    }

    private static IEnumerable<string> ReadEnabledDetailFeatures(Material material) =>
        material.GetTag(EnabledDetailFeaturesTag, false, string.Empty)
            .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(feature => feature.StartsWith("kw:", StringComparison.Ordinal) || feature.StartsWith("prop:", StringComparison.Ordinal));

    private void ApplyDetailNormalOpacity(Material material, float opacity)
    {
        if (material == null)
        {
            return;
        }

        bool adjustedAny = false;

        foreach (var property in DetailNormalStrengthProperties)
        {
            if (!material.HasProperty(property))
            {
                continue;
            }

            float current = material.GetFloat(property);
            float target = Mathf.Clamp01(opacity);

            if (Mathf.Approximately(current, target))
            {
                float nudge = target < 0.5f ? Mathf.Min(target + 0.0001f, 1f) : Mathf.Max(target - 0.0001f, 0f);

                if (!Mathf.Approximately(nudge, target))
                {
                    material.SetFloat(property, nudge);
                }
                else
                {
                    material.SetFloat(property, target == 0f ? 0.0001f : Mathf.Clamp01(target - 0.0001f));
                }
            }

            material.SetFloat(property, target);
            adjustedAny = true;
        }

        if (!adjustedAny && material.HasProperty("_DetailNormalMapScale"))
        {
            // Fallback in case property list missed the active property
            float target = Mathf.Clamp01(opacity);
            float current = material.GetFloat("_DetailNormalMapScale");

            if (Mathf.Approximately(current, target))
            {
                float nudge = target < 0.5f ? Mathf.Min(target + 0.0001f, 1f) : Mathf.Max(target - 0.0001f, 0f);

                if (!Mathf.Approximately(nudge, target))
                {
                    material.SetFloat("_DetailNormalMapScale", nudge);
                }
                else
                {
                    material.SetFloat("_DetailNormalMapScale", target == 0f ? 0.0001f : Mathf.Clamp01(target - 0.0001f));
                }
            }

            material.SetFloat("_DetailNormalMapScale", target);
        }
    }

    private bool TrySetDetailNormalTexture(Material material, Texture texture)
    {
        if (material == null)
        {
            return false;
        }

        foreach (var property in DetailNormalTextureProperties)
        {
            if (!material.HasProperty(property))
            {
                continue;
            }

            material.SetTexture(property, texture);
            return true;
        }

        return false;
    }

    // The detail normal keywords the material's shader declares. Checking the declared names first avoids Unity's error logging.
    private static List<(LocalKeyword keyword, string name)> ResolveDetailNormalKeywords(Material material)
    {
        var result = new List<(LocalKeyword keyword, string name)>();
        if (material == null || material.shader == null)
        {
            return result;
        }

        var shaderKeywordNames = material.shader.keywordSpace.keywordNames;
        // The shader's own detail toggles first: Poiyomi 7.3 to 9.x compile their detail normals only with the keyword
        // their "Enable" toggle switches ([ThryToggle(FINALPASS)] _DetailEnabled), which no list of names can guess.
        foreach (var candidate in DetailNormalToggleKeywords(material.shader).Concat(DetailNormalKeywordCandidates).Distinct())
        {
            if (!shaderKeywordNames.Contains(candidate) || result.Any(r => r.name == candidate)) continue;
            var localKeyword = new LocalKeyword(material.shader, candidate);
            if (localKeyword.isValid) result.Add((localKeyword, candidate));
        }
        return result;
    }

    /// <summary>
    /// The keywords the shader's detail normal toggles switch on when set from their inspector: [Toggle(KEYWORD)],
    /// [ThryToggle(KEYWORD)], or a bare [Toggle] (PROPERTY_ON). Setting the toggle's value from code does not switch them.
    /// </summary>
    internal static IEnumerable<string> DetailNormalToggleKeywords(Shader shader)
    {
        if (shader == null) yield break;
        foreach (string property in DetailNormalToggleProperties.Distinct())
        {
            int index = shader.FindPropertyIndex(property);
            if (index < 0) continue;
            foreach (string attribute in shader.GetPropertyAttributes(index) ?? Array.Empty<string>())
            {
                string keyword = ToggleKeyword(property, attribute);
                if (keyword != null) yield return keyword;
            }
        }
    }

    // "ThryToggle(FINALPASS)" → FINALPASS, "Toggle" → _DETAILENABLED_ON; null for any other attribute ("ToggleUI" sets no keyword).
    private static string ToggleKeyword(string property, string attribute)
    {
        string text = (attribute ?? string.Empty).Trim();
        int open = text.IndexOf('(');
        string name = open < 0 ? text : text.Substring(0, open).Trim();
        if (name != "Toggle" && name != "ThryToggle" && name != "MaterialToggle") return null;
        if (open < 0) return property.ToUpperInvariant() + "_ON";
        int close = text.LastIndexOf(')');
        string argument = text.Substring(open + 1, (close > open ? close : text.Length) - open - 1).Split(',')[0].Trim();
        if (argument.Length == 0 || argument == "true" || argument == "false") return property.ToUpperInvariant() + "_ON";
        return argument;
    }

    /// <summary>
    /// Why custom veins cannot show on this material, in plain words for MCB's window; null when they can. A locked
    /// material (Poiyomi's Lock In) only draws what was switched on when it was locked; another shader may have no detail
    /// normal map at all.
    /// </summary>
    public string WhyNoVeins(Material material)
    {
        if (material == null) return null;
        string shader = material.shader != null ? material.shader.name : "(missing shader)";
        if (IsMaterialLocked(material))
            return $"The material '{material.name}' is locked (Poiyomi's Lock In), so veins added now would not show. Unlock and re-apply unlocks it and adds them; Poiyomi locks it again when you upload.";
        if (!IsShaderSupported(shader))
            return $"The material '{material.name}' uses '{shader}', which MCB cannot put veins on. Use Poiyomi Toon on it to have the custom veins.";
        if (!DetailNormalTextureProperties.Any(material.HasProperty))
            return $"The material '{material.name}' uses '{shader}', which has no detail normal map for the veins. Use a newer Poiyomi Toon on it to have the custom veins.";
        return null;
    }
    private void PrepareMaterialEdit(SkinnedMeshRenderer smr, Material material, string undoLabel)
    {
        if (smr == null || material == null)
        {
            return;
        }

        Undo.RecordObject(material, undoLabel);
        Undo.RecordObject(smr, undoLabel);
    }

    private void ForceRendererRefresh(SkinnedMeshRenderer smr)
    {
        if (smr == null)
        {
            return;
        }

        var propertyBlock = new MaterialPropertyBlock();
        smr.GetPropertyBlock(propertyBlock);
        smr.SetPropertyBlock(propertyBlock);

        var materials = smr.sharedMaterials;
        if (materials != null && materials.Length > 0)
        {
            var tempMaterials = materials.ToArray();
            int swapIndex = System.Array.FindIndex(tempMaterials, mat => mat != null);

            if (swapIndex >= 0)
            {
                var original = tempMaterials[swapIndex];
                tempMaterials[swapIndex] = null;
                smr.sharedMaterials = tempMaterials;
                tempMaterials[swapIndex] = original;
                smr.sharedMaterials = tempMaterials;
            }
            else
            {
                smr.sharedMaterials = tempMaterials;
            }
        }
        else
        {
            smr.sharedMaterials = materials;
        }

        bool wasEnabled = smr.enabled;
        smr.enabled = false;
        smr.enabled = wasEnabled;

        SceneView.RepaintAll();
        EditorApplication.QueuePlayerLoopUpdate();
    }
    private void FinalizeMaterialEdit(SkinnedMeshRenderer smr, Material material)
    {
        if (smr == null || material == null)
        {
            return;
        }

        touchedMaterials.Add(material);
        EditorUtility.SetDirty(material);
        EditorUtility.SetDirty(smr);

        if (PrefabUtility.IsPartOfPrefabInstance(smr))
        {
            PrefabUtility.RecordPrefabInstancePropertyModifications(smr);
        }

        var sharedMaterials = smr.sharedMaterials;
        if (sharedMaterials != null)
        {
            smr.sharedMaterials = sharedMaterials.ToArray();
        }

        smr.UpdateGIMaterials();
        ForceRendererRefresh(smr);
    }


    /// <summary>
    /// Determines whether the provided material references a locked Poiyomi shader.
    /// </summary>
    public bool IsMaterialLocked(Material material)
    {
        if (material == null || material.shader == null)
        {
            return false;
        }

        return material.shader.name.StartsWith("Hidden/", StringComparison.Ordinal) &&
               !string.IsNullOrEmpty(material.GetTag("OriginalShader", false, string.Empty));
    }

    /// <summary>
    /// Attempts to unlock a locked material by restoring its original shader reference.
    /// </summary>
    public bool UnlockMaterial(Material material)
    {
        if (material == null)
        {
            MCBLogger.LogError("[MaterialService] Material is null");
            return false;
        }

        Shader lockedShader = material.shader;

        if (!lockedShader.name.StartsWith("Hidden/", StringComparison.Ordinal))
        {
            MCBLogger.LogWarning($"[MaterialService] Shader {lockedShader.name} is not locked");
            return true;
        }

        Shader originalShader = UnlockedShaderOf(material);
        if (originalShader == null)
        {
            return false;
        }

        string renderType = material.GetTag("RenderType", false, string.Empty);
        int renderQueue = material.renderQueue;

        Undo.RecordObject(material, "Unlock Material Shader");

        material.shader = originalShader;
        material.SetOverrideTag("RenderType", renderType);
        material.renderQueue = renderQueue;

        string originalKeywords = material.GetTag("OriginalKeywords", false, string.Empty);
        if (!string.IsNullOrEmpty(originalKeywords))
        {
            material.shaderKeywords = originalKeywords.Split(' ');
        }

        EditorUtility.SetDirty(material);

        MCBLogger.Log($"[MaterialService] Successfully unlocked material shader from '{lockedShader.name}' to '{originalShader.name}'");
        return true;
    }

    /// <summary>
    /// Unlocks every locked material of a group, or none: each one's original shader is found before any changes, so a
    /// material that cannot be unlocked never leaves the others of its group half done.
    /// </summary>
    public bool UnlockAll(IReadOnlyList<Material> materials)
    {
        if (materials == null)
        {
            return true;
        }

        var locked = materials.Where(material => material != null && IsMaterialLocked(material)).Distinct().ToList();
        if (locked.Any(material => UnlockedShaderOf(material) == null))
        {
            return false;
        }

        return locked.All(UnlockMaterial);
    }

    /// <summary>The shader a locked material goes back to when unlocked, or null when it cannot be found.</summary>
    public Shader UnlockedShaderOf(Material material)
    {
        string originalShaderName = material.GetTag("OriginalShader", false, string.Empty);
        if (string.IsNullOrEmpty(originalShaderName))
        {
            MCBLogger.LogError("[MaterialService] Original shader name not saved to material, could not unlock");
            return null;
        }

        Shader originalShader = Shader.Find(originalShaderName);

        if (originalShader == null)
        {
            MCBLogger.LogWarning($"[MaterialService] Original shader '{originalShaderName}' could not be found by exact match, trying fallback strategies...");
            originalShader = FindShaderByBaseName(originalShaderName);

            if (originalShader != null)
            {
                MCBLogger.Log($"[MaterialService] Found similar shader '{originalShader.name}' by base name matching");
            }
        }

        if (originalShader == null)
        {
            MCBLogger.LogError($"[MaterialService] Could not find any matching shader for '{originalShaderName}'");
        }

        return originalShader;
    }

    private void ApplyLightingModeKeywords(Material material, int activeIndex)
    {
        if (material == null)
        {
            return;
        }

        for (int i = 0; i < LightingModeKeywords.Length; i++)
        {
            string keyword = LightingModeKeywords[i];
            if (string.IsNullOrEmpty(keyword))
            {
                continue;
            }

            if (i == activeIndex)
            {
                material.EnableKeyword(keyword);
            }
            else
            {
                material.DisableKeyword(keyword);
            }
        }
    }

    private Shader FindShaderByBaseName(string originalShaderName)
    {
        string baseName = originalShaderName;
        int lastSlashIndex = originalShaderName.LastIndexOf('/');
        if (lastSlashIndex >= 0 && lastSlashIndex < originalShaderName.Length - 1)
        {
            baseName = originalShaderName.Substring(lastSlashIndex + 1);
        }

        if (string.IsNullOrEmpty(baseName))
        {
            return null;
        }

        var shaderInfos = ShaderUtil.GetAllShaderInfo();

        foreach (var shaderInfo in shaderInfos)
        {
            if (!shaderInfo.supported)
            {
                continue;
            }

            if (shaderInfo.name.StartsWith("Hidden/", StringComparison.Ordinal))
            {
                continue;
            }

            Shader shader = Shader.Find(shaderInfo.name);
            if (shader == null)
            {
                continue;
            }

            string shaderBaseName = shader.name;
            int shaderLastSlash = shader.name.LastIndexOf('/');
            if (shaderLastSlash >= 0 && shaderLastSlash < shader.name.Length - 1)
            {
                shaderBaseName = shader.name.Substring(shaderLastSlash + 1);
            }

            if (shaderBaseName.Equals(baseName, StringComparison.OrdinalIgnoreCase))
            {
                return shader;
            }
        }

        Shader bestMatch = null;
        int bestScore = int.MaxValue;

        foreach (var shaderInfo in shaderInfos)
        {
            if (!shaderInfo.supported)
            {
                continue;
            }

            if (shaderInfo.name.StartsWith("Hidden/", StringComparison.Ordinal))
            {
                continue;
            }

            Shader shader = Shader.Find(shaderInfo.name);
            if (shader == null)
            {
                continue;
            }

            int score = CalculateShaderNameDistance(originalShaderName, shader.name);
            if (score < originalShaderName.Length / 2 && score < bestScore)
            {
                bestScore = score;
                bestMatch = shader;
            }
        }

        return bestMatch;
    }

    private int CalculateShaderNameDistance(string name1, string name2)
    {
        string normalized1 = name1.ToLowerInvariant().Replace(" ", string.Empty).Replace(".", string.Empty).Replace("/", string.Empty);
        string normalized2 = name2.ToLowerInvariant().Replace(" ", string.Empty).Replace(".", string.Empty).Replace("/", string.Empty);

        int[,] distance = new int[normalized1.Length + 1, normalized2.Length + 1];

        for (int i = 0; i <= normalized1.Length; i++)
        {
            distance[i, 0] = i;
        }

        for (int j = 0; j <= normalized2.Length; j++)
        {
            distance[0, j] = j;
        }

        for (int i = 1; i <= normalized1.Length; i++)
        {
            for (int j = 1; j <= normalized2.Length; j++)
            {
                int cost = normalized1[i - 1] == normalized2[j - 1] ? 0 : 1;

                distance[i, j] = Math.Min(
                    Math.Min(distance[i - 1, j] + 1, distance[i, j - 1] + 1),
                    distance[i - 1, j - 1] + cost);
            }
        }

        return distance[normalized1.Length, normalized2.Length];
    }

}
#endif
