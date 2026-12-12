#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class AvatarSceneMeshProvenanceService
{
    /// <summary>
    /// The original of a mesh another tool shows in its place while editing it (Orbiters Mixer's working copies, which are
    /// no assets), null for any other mesh. Set by MCB's Mixer integration.
    /// </summary>
    public static Func<Mesh, Mesh> WorkingMeshOriginal;

    /// <summary>The mesh a scene renderer's mesh stands for: the original of a working copy, else the mesh itself.</summary>
    public static Mesh SourceOf(Mesh mesh)
    {
        if (mesh == null) return null;
        var original = WorkingMeshOriginal?.Invoke(mesh);
        return original != null ? original : mesh;
    }

    /// <summary>
    /// The model file (FBX) a scene mesh comes from: its own, or the one an applied native mesh was made from, through a
    /// working copy (an avatar whose meshes were all in a Mixer session matched no custom base: MCB took an outfit's FBX
    /// for the base model). Null for other meshes.
    /// </summary>
    public static string ModelPathOf(Mesh mesh)
    {
        mesh = SourceOf(mesh);
        string assetPath = mesh != null ? AssetDatabase.GetAssetPath(mesh) : null;
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        if (AssetImporter.GetAtPath(assetPath) is ModelImporter) return assetPath.Replace("\\", "/");

        var payload = AssetDatabase.LoadMainAssetAtPath(assetPath) as NativeMeshPayloadAsset;
        string sourcePath = MCBUtils.ToUnityPath(payload?.sourceFbxPath);
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;
        if (AssetImporter.GetAtPath(sourcePath) is ModelImporter) return sourcePath;
        return MovedSource(sourcePath, payload.sourceFbxHash);
    }

    // Where each payload's source model was found when it is not at the creator's path (null: nowhere), per session: the
    // lookup runs on every detection and refresh, and says what it did not find once.
    private static readonly Dictionary<string, string> MovedSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The person's copy of a payload's source model that is not at the creator's path (a moved or renamed package
    /// folder): a model file of the same name with the same content. Null when there is none, said once per session.
    /// </summary>
    private static string MovedSource(string sourcePath, string sourceHash)
    {
        string key = sourcePath + "|" + (sourceHash ?? string.Empty);
        if (MovedSources.TryGetValue(key, out string known) && (known == null || AssetImporter.GetAtPath(known) is ModelImporter)) return known;
        string name = System.IO.Path.GetFileName(sourcePath);
        string found = string.IsNullOrEmpty(sourceHash) ? null : AssetDatabase.FindAssets(System.IO.Path.GetFileNameWithoutExtension(sourcePath) + " t:Model")
            .Select(AssetDatabase.GUIDToAssetPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => string.Equals(System.IO.Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(path => string.Equals(LegacyMigrationService.CachedHash(path), sourceHash, StringComparison.OrdinalIgnoreCase));
        bool first = !MovedSources.ContainsKey(key);
        MovedSources[key] = found;
        if (found == null && first)
            MCBLogger.LogWarning(MissingSourceMessage(name));
        return found;
    }

    internal static string MissingSourceMessage(string modelName) =>
        $"[MCB] The base model '{modelName}' the installed version was made from is not in this project (MCB looked for it by name and content). "
        + "The installed version keeps working. To install another version or go back to the original, import the base's original package from its creator into this project.";

    /// <summary>Tests: forget what <see cref="MovedSource"/> found and said.</summary>
    internal static void ForgetMovedSources() => MovedSources.Clear();

    public static IEnumerable<string> GetAdditionalDiscoverySources(MyCustomBase owner, bool hasMeshSources)
    {
        if (owner == null) yield break;
        if (owner.specifyCustomBaseFbx)
        {
            foreach (var model in owner.baseFbxFiles)
                if (model != null) yield return AssetDatabase.GetAssetPath(model);
            yield break;
        }
        // Applied native meshes no longer reference their FBX. Use the models recorded when the version was applied,
        // else the applied version's source bindings, never the accumulated auto-detection list from another avatar.
        if (owner.appliedCustomBaseAssetId > 0 && owner.versionOriginalModels.Count > 0)
        {
            foreach (var model in owner.versionOriginalModels)
                if (model != null) yield return AssetDatabase.GetAssetPath(model);
            yield break;
        }
        var sources = owner.appliedCustomBaseVersion?.sourceFiles;
        if (owner.appliedCustomBaseAssetId > 0 && sources != null && sources.Length > 0)
        {
            foreach (var source in sources)
                yield return AvatarPathOverrideService.ResolveLocalTargetPath(owner, source, false);
            yield break;
        }
        if (!hasMeshSources)
        {
            var animator = AvatarPaths.Root(owner).GetComponent<Animator>();
            string path = animator != null ? AssetDatabase.GetAssetPath(animator.avatar) : null;
            if (!string.IsNullOrEmpty(path) && path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) yield return path;
        }
    }

    public sealed class ReplacedRenderer
    {
        public string rendererPath;
        public string rendererName;
        public string expectedSourcePath;
        public string currentMeshAssetPath;
    }

    public static List<ReplacedRenderer> FindReplacedBaseRenderers(
        Transform avatarRoot,
        IEnumerable<string> baseFbxPaths)
    {
        return FindReplacedRenderers(avatarRoot, BuildExpectedSourcePaths(baseFbxPaths));
    }

    public static List<ReplacedRenderer> FindReplacedRenderers(
        Transform avatarRoot,
        IReadOnlyDictionary<string, string> expectedSourcePathByRendererPath)
    {
        var result = new List<ReplacedRenderer>();
        if (avatarRoot == null || expectedSourcePathByRendererPath == null || expectedSourcePathByRendererPath.Count == 0)
        {
            return result;
        }

        foreach (var renderer in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer == null || renderer.sharedMesh == null) continue;
            string rendererPath = AnimationUtility.CalculateTransformPath(renderer.transform, avatarRoot);
            if (!expectedSourcePathByRendererPath.TryGetValue(rendererPath, out string expectedSourcePath)) continue;

            string currentMeshAssetPath = AvatarPathOverrideService.NormalizeUnityPath(
                AssetDatabase.GetAssetPath(renderer.sharedMesh));
            if (string.Equals(currentMeshAssetPath, expectedSourcePath, StringComparison.OrdinalIgnoreCase)) continue;

            result.Add(new ReplacedRenderer
            {
                rendererPath = rendererPath,
                rendererName = renderer.name,
                expectedSourcePath = expectedSourcePath,
                currentMeshAssetPath = currentMeshAssetPath
            });
        }

        return result;
    }

    private static Dictionary<string, string> BuildExpectedSourcePaths(IEnumerable<string> baseFbxPaths)
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string suppliedPath in baseFbxPaths ?? Enumerable.Empty<string>())
        {
            string baseFbxPath = AvatarPathOverrideService.NormalizeUnityPath(suppliedPath);
            var baseFbx = AssetDatabase.LoadAssetAtPath<GameObject>(baseFbxPath);
            if (baseFbx == null) continue;

            foreach (var renderer in baseFbx.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer == null || renderer.sharedMesh == null) continue;
                string rendererPath = AnimationUtility.CalculateTransformPath(renderer.transform, baseFbx.transform);
                if (!expected.ContainsKey(rendererPath))
                {
                    expected[rendererPath] = baseFbxPath;
                }
            }
        }
        return expected;
    }
}
#endif
