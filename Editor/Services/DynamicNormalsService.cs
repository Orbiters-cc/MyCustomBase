#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using MCBEditorUtils;

public class DynamicNormalsService
{
    private readonly McbSession editor;
    private List<string> activeBlendshapes = new List<string>();
    private Dictionary<SkinnedMeshRenderer, Mesh> originalMeshes = new Dictionary<SkinnedMeshRenderer, Mesh>();

    public DynamicNormalsService(McbSession editor)
    {
        this.editor = editor;
    }

    public List<string> GetActiveBlendshapes()
    {
        return new List<string>(activeBlendshapes);
    }

    public void FlushOriginalMeshes()
    {
        int count = originalMeshes.Count;
        originalMeshes.Clear();
        MCBLogger.Log($"[DynamicNormals] Flushed {count} original mesh reference(s) from cache.");
    }

    public void Apply(IReadOnlyList<MeshBlendshapeSelection> selections)
    {
        if (editor.customBaseTarget == null) return;
        var root = AvatarPaths.Root(editor.customBaseTarget);
        var resolved = selections.Select(s => (selection: s, renderer: AvatarPaths.Renderer(root, s.mesh))).ToArray();
        foreach (var item in resolved)
        {
            if (item.renderer?.sharedMesh == null) throw new System.InvalidOperationException("Missing normal renderer: " + item.selection.mesh);
            foreach (string name in item.selection.names)
                if (item.renderer.sharedMesh.GetBlendShapeIndex(name) < 0) throw new System.InvalidOperationException("Missing normal blendshape: " + name);
        }
        activeBlendshapes.Clear();
        foreach (var item in resolved)
        {
            var renderer = item.renderer;
            if (item.selection.names.Count == 0) continue;
            if (!originalMeshes.ContainsKey(renderer)) originalMeshes[renderer] = renderer.sharedMesh;
            Undo.RecordObject(renderer, "Apply dynamic normals");
            // Rebuild from the retained source when the explicit selection changes.
            renderer.sharedMesh = originalMeshes[renderer];
            DynamicNormals.ForRoot(root).limitToMeshes(new[] { renderer }).applyToBlendshapes(item.selection.names)
                .withBoneTranslations(LegSeparation(renderer)).enable(true).Apply();
            activeBlendshapes.AddRange(item.selection.names);
            EditorUtility.SetDirty(renderer);
        }
    }

    public void Apply(bool includeBody = true, bool includeFlexing = true)
    {
        if (editor.customBaseTarget == null) return;
        var root = AvatarPaths.Root(editor.customBaseTarget);
        var selection = FlagSelection(root, includeBody, includeFlexing);
        if (selection != null) Apply(new[] { selection });
    }

    // The older versions' flags: the Body's blendshapes named after muscles (body) or flexing.
    private static MeshBlendshapeSelection FlagSelection(Transform root, bool includeBody, bool includeFlexing)
    {
        var body = MeshFinder.FindMeshPrioritizingRoot(root, "Body");
        if (body?.sharedMesh == null) return null;
        var names = Enumerable.Range(0, body.sharedMesh.blendShapeCount).Select(body.sharedMesh.GetBlendShapeName)
            .Where(n => (includeBody && n.IndexOf("muscle", System.StringComparison.OrdinalIgnoreCase) >= 0)
                || (includeFlexing && n.IndexOf("flex", System.StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        return new MeshBlendshapeSelection { mesh = AnimationUtility.CalculateTransformPath(body.transform, root), names = names };
    }

    /// <summary>
    /// The blendshapes whose normals the avatar recalculates: the creator's selection, else the applied customization's,
    /// else the applied version's (its selection, or its body/flexing flags).
    /// </summary>
    public static List<MeshBlendshapeSelection> Selections(MyCustomBase target)
    {
        if (target.creatorCustomization?.dynamicNormalBlendshapes?.Count > 0) return target.creatorCustomization.dynamicNormalBlendshapes;
        if (target.appliedCustomization?.dynamicNormalBlendshapes?.Count > 0) return target.appliedCustomization.dynamicNormalBlendshapes;
        var extra = target.appliedCustomBaseVersion?.extraCustomization;
        var versionSelection = VersionCustomization.Read(extra).dynamicNormalBlendshapes;
        if (versionSelection.Count > 0) return versionSelection;
        bool body = ExtraCustomizationUtils.HasFlag(extra, "dynamicNormalBody"), flexing = ExtraCustomizationUtils.HasFlag(extra, "dynamicNormalFlexing");
        var flagged = body || flexing ? FlagSelection(AvatarPaths.Root(target), body, flexing) : null;
        return flagged != null ? new List<MeshBlendshapeSelection> { flagged } : new List<MeshBlendshapeSelection>();
    }

    // Of a mesh's vertices, the share whose normal a blendshape turns without moving them, from which its normals are wrong.
    private const float StrayNormals = .25f;

    /// <summary>
    /// The creator's selection for a version's build, with the blendshapes the version's own animations move on the same
    /// meshes whose normals the payload would ship as the model has them, plainly wrong: they turn the normals of large areas
    /// that don't move. A flex split in a left and a right half after the selection was made stays out of it (Ultirex V5's
    /// "lats flexing left": jagged grey patches on the chest). Other shapes ship without normals and shade as the body does.
    /// </summary>
    internal static List<MeshBlendshapeSelection> WithAnimated(IReadOnlyList<MeshBlendshapeSelection> selections, GameObject logic, GameObject model,
        IEnumerable<ModelFileSmrPathData> smrPaths)
    {
        var result = (selections ?? new List<MeshBlendshapeSelection>()).Select(s => new MeshBlendshapeSelection { mesh = s.mesh, names = s.names.ToList() }).ToList();
        if (result.All(s => s.names.Count == 0) || logic == null || model == null) return result;
        var animated = DrivenBlendShapes.Animated(logic.transform);
        foreach (var selection in result.Where(s => s.names.Count > 0))
        {
            string path = smrPaths?.FirstOrDefault(m => m != null && m.avatarPath == selection.mesh)?.fbxMeshPath ?? selection.mesh;
            var mesh = AvatarPaths.Renderer(model.transform, path)?.sharedMesh;
            if (mesh == null) continue;
            var added = animated[selection.mesh.Substring(selection.mesh.LastIndexOf('/') + 1)]
                .Where(name => !selection.names.Contains(name) && NativeMeshPayloadService.WritesOwnNormals(mesh, name, true) && TurnsStillNormals(mesh, mesh.GetBlendShapeIndex(name))).OrderBy(name => name, System.StringComparer.Ordinal).ToList();
            if (added.Count == 0) continue;
            selection.names.AddRange(added);
            MCBLogger.Log($"[DynamicNormals] {added.Count} more blendshapes of {selection.mesh} get their normals recalculated: the version's animations move them and their own normals are wrong ({string.Join(", ", added)}).");
        }
        return result;
    }

    private static bool TurnsStillNormals(Mesh mesh, int shape)
    {
        if (shape < 0) return false;
        var vertices = new Vector3[mesh.vertexCount]; var normals = new Vector3[mesh.vertexCount]; var tangents = new Vector3[mesh.vertexCount];
        mesh.GetBlendShapeFrameVertices(shape, mesh.GetBlendShapeFrameCount(shape) - 1, vertices, normals, tangents);
        int stray = 0;
        for (int i = 0; i < vertices.Length; i++)
            if (vertices[i].sqrMagnitude < 1e-12f && normals[i].sqrMagnitude > 1e-6f) stray++;
        return stray > vertices.Length * StrayNormals;
    }

    private Dictionary<string, Vector3> LegSeparation(SkinnedMeshRenderer renderer) => LegSeparation(editor.customBaseTarget, renderer);

    /// <summary>
    /// The legs moved apart (by bone name) while normals are computed, when the avatar asks for it: surfaces a blendshape
    /// presses together (inner thighs, crotch) don't mix.
    /// </summary>
    internal static Dictionary<string, Vector3> LegSeparation(MyCustomBase target, SkinnedMeshRenderer renderer)
    {
        var result = new Dictionary<string, Vector3>(System.StringComparer.OrdinalIgnoreCase);
        if (!target.useAPoseForDynamicNormals) return result;
        foreach (var bone in renderer.bones.Where(b => b != null))
        {
            if (!Orbiters.Toolkit.Armature.BoneNames.TryInferHumanoid(bone.name, out var humanoid)) continue;
            if (humanoid != HumanBodyBones.LeftUpperLeg && humanoid != HumanBodyBones.RightUpperLeg) continue;
            var offset = new Vector3(humanoid == HumanBodyBones.LeftUpperLeg ? -.15f : .15f, 0, 0);
            foreach (var child in bone.GetComponentsInChildren<Transform>(true)) result[child.name] = offset;
        }
        return result;
    }

    public void Remove()
    {
        Remove(null);
    }

    public void Remove(IEnumerable<string> preferredFbxPaths)
    {
        if (editor.customBaseTarget == null) return;
        var root = AvatarPaths.Root(editor.customBaseTarget);
        var paths = editor.customBaseTarget.appliedCustomization.dynamicNormalBlendshapes.Select(s => s.mesh).ToHashSet();
        var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == "Body"
            || paths.Contains(AnimationUtility.CalculateTransformPath(r.transform, root)) || originalMeshes.ContainsKey(r)).ToArray();
        var remove = new HashSet<string>();
        foreach (var renderer in renderers)
        {
            var current = renderer.sharedMesh;
            if (current == null) continue;
            if (!originalMeshes.TryGetValue(renderer, out var original))
            {
                if (!current.name.Contains("(DynamicNormals)")) continue;
                original = FindOriginalMeshInAssets(NormalizeDynamicNormalsMeshName(current.name), GetPreferredFbxPaths(preferredFbxPaths));
            }
            if (original == null) throw new System.InvalidOperationException("Cannot restore the original mesh for " + renderer.name);
            remove.Add(AssetDatabase.GetAssetPath(current));
            Undo.RecordObject(renderer, "Remove dynamic normals"); renderer.sharedMesh = original;
            EditorUtility.SetDirty(renderer); originalMeshes.Remove(renderer);
        }
        foreach (string path in remove) DeleteMeshAssetIfDynamicNormals(path);
        activeBlendshapes.Clear();
    }

    private static string NormalizeDynamicNormalsMeshName(string meshName)
    {
        if (string.IsNullOrWhiteSpace(meshName))
        {
            return meshName;
        }

        return meshName
            .Replace(" (DynamicNormals)", "")
            .Replace("(DynamicNormals)", "")
            .Trim();
    }

    private void DeleteMeshAssetIfDynamicNormals(string assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
        {
            return;
        }

        string normalizedPath = assetPath.Replace("\\", "/");
        if (!normalizedPath.EndsWith("_DynamicNormals.asset", System.StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (AssetDatabase.LoadAssetAtPath<Mesh>(normalizedPath) == null)
        {
            return;
        }

        if (AssetDatabase.DeleteAsset(normalizedPath))
        {
            MCBLogger.Log($"[DynamicNormals] Deleted current dynamic normals asset at: {normalizedPath}");
        }
        else
        {
            Debug.LogWarning($"[DynamicNormals] Failed to delete current dynamic normals asset at: {normalizedPath}");
        }
    }

    private List<string> GetPreferredFbxPaths(IEnumerable<string> preferredFbxPaths)
    {
        var paths = new List<string>();
        foreach (string path in preferredFbxPaths ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string normalized = MCBUtils.ToUnityPath(path);
            if (!paths.Contains(normalized, System.StringComparer.OrdinalIgnoreCase))
            {
                paths.Add(normalized);
            }
        }

        var baseFbxFilesProp = editor.serializedObject.FindProperty("baseFbxFiles");
        if (baseFbxFilesProp != null)
        {
            for (int i = 0; i < baseFbxFilesProp.arraySize; i++)
            {
                var fbx = baseFbxFilesProp.GetArrayElementAtIndex(i).objectReferenceValue as GameObject;
                if (fbx == null)
                {
                    continue;
                }

                string path = MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(fbx));
                if (!string.IsNullOrWhiteSpace(path) &&
                    !paths.Contains(path, System.StringComparer.OrdinalIgnoreCase))
                {
                    paths.Add(path);
                }
            }
        }

        if (paths.Count > 0)
        {
            MCBLogger.Log($"[DynamicNormals] Preferred original mesh FBX path(s): {string.Join(", ", paths)}");
        }

        return paths;
    }

    private Mesh FindOriginalMeshInAssets(string meshName, IEnumerable<string> preferredFbxPaths)
    {
        var preferredPaths = (preferredFbxPaths ?? Enumerable.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(MCBUtils.ToUnityPath)
            .Distinct(System.StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string preferredPath in preferredPaths)
        {
            var mesh = FindMeshAtPath(meshName, preferredPath);
            if (mesh != null)
            {
                MCBLogger.Log($"[DynamicNormals] Found original mesh in preferred FBX at: {preferredPath}");
                return mesh;
            }
        }

        // Search for mesh assets with the given name
        string[] guids = AssetDatabase.FindAssets($"t:Mesh {meshName}");
        Mesh fallbackMesh = null;
        
        foreach (string guid in guids)
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            
            // Load all assets at this path (FBX files can contain multiple meshes)
            var assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            
            foreach (var asset in assets)
            {
                if (asset is Mesh mesh && mesh.name == meshName)
                {
                    // Store as fallback if we don't find the preferred one
                    if (fallbackMesh == null)
                    {
                        fallbackMesh = mesh;
                        MCBLogger.Log($"[DynamicNormals] Found fallback mesh at: {assetPath}");
                    }
                }
            }
            
        }

        if (fallbackMesh != null)
        {
            Debug.LogWarning($"[DynamicNormals] Using fallback mesh (preferred FBX path not found or not specified).");
            return fallbackMesh;
        }
        
        Debug.LogWarning($"[DynamicNormals] Could not find mesh '{meshName}' in asset database.");
        return null;
    }

    private static Mesh FindMeshAtPath(string meshName, string assetPath)
    {
        if (string.IsNullOrWhiteSpace(meshName) || string.IsNullOrWhiteSpace(assetPath))
        {
            return null;
        }

        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(MCBUtils.ToUnityPath(assetPath)))
        {
            if (asset is Mesh mesh && mesh.name == meshName)
            {
                return mesh;
            }
        }

        return null;
    }

    private void DeleteDynamicNormalsAsset(Mesh originalMesh)
    {
        if (originalMesh == null) return;

        // Get the original mesh asset path
        string originalMeshPath = AssetDatabase.GetAssetPath(originalMesh);
        if (string.IsNullOrEmpty(originalMeshPath))
        {
            MCBLogger.Log("[DynamicNormals] Original mesh has no asset path, no dynamic normals asset to delete.");
            return;
        }

        // Construct the expected dynamic normals asset path (same logic as in DynamicNormals.cs)
        string directory = System.IO.Path.GetDirectoryName(originalMeshPath);
        string meshNameSafe = originalMesh.name.Replace(" ", "_").Replace("(", "").Replace(")", "");
        string assetPath = System.IO.Path.Combine(directory, $"{meshNameSafe}_DynamicNormals.asset").Replace("\\", "/");

        // Delete the asset if it exists
        if (AssetDatabase.LoadAssetAtPath<Mesh>(assetPath) != null)
        {
            bool deleted = AssetDatabase.DeleteAsset(assetPath);
            if (deleted)
            {
                MCBLogger.Log($"[DynamicNormals] Deleted dynamic normals asset at: {assetPath}");
            }
            else
            {
                Debug.LogWarning($"[DynamicNormals] Failed to delete dynamic normals asset at: {assetPath}");
            }
        }
        else
        {
            MCBLogger.Log($"[DynamicNormals] No dynamic normals asset found at: {assetPath}");
        }
    }

    private void AddHierarchyToSet(Transform root, HashSet<Transform> set)
    {
        if (root == null) return;
        set.Add(root);
        foreach (Transform child in root)
        {
            AddHierarchyToSet(child, set);
        }
    }
}
#endif
