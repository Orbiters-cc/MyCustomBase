using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Causes found in Orbiters' issue reports (December 2026), each through the code path that sent them: a renderer of the
/// version's model taken for a bone, a moved base model warned about on every refresh, veins that never showed on
/// Poiyomi 8/9 or on a locked material, a version fetch started without a model, the armature debug material looked
/// for in the wrong folder.
/// </summary>
public sealed class ProductionIssueRegressionTests
{
    private const string Folder = "Assets/McbIssueTests";
    private readonly List<Object> owned = new List<Object>();
    private readonly List<(string message, LogType type)> logged = new List<(string, LogType)>();
    private int level;

    private void Listen(string message, string stack, LogType type) => logged.Add((message, type));
    private void Note(string message, LogType type) => logged.Add((message, type));

    [SetUp] public void Begin()
    {
        level = MCBLogger.IssueMinLevel;
        logged.Clear();
        MCBLogger.IssueMinLevel = 1;
        MCBLogger.IssueLogged += Listen;
        MCBLogger.IssueNoted += Note;
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "McbIssueTests");
    }

    [TearDown] public void End()
    {
        MCBLogger.IssueLogged -= Listen;
        MCBLogger.IssueNoted -= Note;
        MCBLogger.IssueMinLevel = level;
        foreach (var o in owned) if (o != null && !AssetDatabase.Contains(o)) Object.DestroyImmediate(o);
        owned.Clear();
        AssetDatabase.DeleteAsset(Folder);
    }

    private T Own<T>(T o) where T : Object { owned.Add(o); return o; }

    private IEnumerable<string> Logged(LogType type) => logged.Where(l => l.type == type).Select(l => l.message);

    // ---- 1. "Could not resolve authoring pose / structural bone transform 'Body'" ----

    [Test] public void AVersionsBodyRendererIsNotLookedForAmongTheBones()
    {
        // As real payloads have it: every object of the version's model in its transform lists, the "Body" renderer too.
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.payloadHash = "raw:issue-body";
        var model = Own(new GameObject("Version")).transform;
        var armature = new GameObject("Armature").transform; armature.SetParent(model, false);
        var hips = new GameObject("Hips").transform; hips.SetParent(armature, false); hips.localPosition = new Vector3(0, 1, 0);
        foreach (var (path, t) in new[] { ("Armature", armature), ("Armature/Hips", hips) })
        {
            payload.bones.Add(new NativeMeshPayloadBone { path = path, localPosition = t.localPosition, localRotation = t.localRotation, localScale = Vector3.one });
            payload.authoringPoseBones.Add(new NativeMeshPayloadAuthoringPoseBone { path = path, localRotationDelta = Quaternion.identity, localScaleMultiplier = Vector3.one });
        }
        payload.bones.Add(new NativeMeshPayloadBone { path = "Body", localRotation = Quaternion.identity, localScale = Vector3.one });
        payload.authoringPoseBones.Add(new NativeMeshPayloadAuthoringPoseBone { path = "Body", localRotationDelta = Quaternion.identity, localScaleMultiplier = Vector3.one });
        var mesh = Own(new Mesh { name = "Body" });
        mesh.vertices = new[] { hips.position, hips.position + Vector3.right * .1f, hips.position + Vector3.up * .1f };
        mesh.triangles = new[] { 0, 1, 2 };
        mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
        mesh.bindposes = new[] { hips.worldToLocalMatrix * model.localToWorldMatrix };
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body", mesh = mesh,
            localRotation = Quaternion.identity, localScale = Vector3.one, rootBonePath = "Armature/Hips", bonePaths = new List<string> { "Armature/Hips" } });

        var avatar = Own(new GameObject("Avatar"));
        avatar.AddComponent<MyCustomBase>();
        var avatarArmature = new GameObject("Armature").transform; avatarArmature.SetParent(avatar.transform, false);
        var avatarHips = new GameObject("Hips").transform; avatarHips.SetParent(avatarArmature, false); avatarHips.localPosition = new Vector3(0, .9f, 0);
        var body = new GameObject("Body"); body.transform.SetParent(avatar.transform, false); body.transform.localPosition = new Vector3(0, 0, .25f);
        body.AddComponent<SkinnedMeshRenderer>();

        NativeMeshPayloadService.ApplyPayloadToAvatar(avatar.transform, payload);
        NativeMeshPayloadService.ApplyPayloadAuthoringPose(avatar.transform, payload);

        CollectionAssert.IsEmpty(Logged(LogType.Warning).Where(m => m.Contains("'Body'")), "The Body renderer is not a bone: nothing to warn about.");
        Assert.AreEqual(new Vector3(0, 0, .25f), body.transform.localPosition, "The renderer's object keeps the person's place.");
        Assert.AreEqual(new Vector3(0, 1, 0), avatarHips.localPosition, "The bones still get the version's pose.");
    }

    // MCB 1.15.4 reports (batch 1215): "Could not resolve structural bone transform 'FthrElbow'" and six more lines at one
    // install. A version's payload lists every object of its model, its other meshes' objects too (Ultirex V5's feather
    // meshes, one payload each, each listing the others), and bones nothing is skinned to. Neither is needed on the avatar.
    // A bone the version's meshes do follow is added by MCB, so it is never missing.
    [Test] public void ObjectsTheVersionsMeshesDoNotFollowAreNotMissed()
    {
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.payloadHash = "raw:issue-feathers";
        var model = Own(new GameObject("Version")).transform;
        var armature = new GameObject("Armature").transform; armature.SetParent(model, false);
        var hips = new GameObject("Hips").transform; hips.SetParent(armature, false); hips.localPosition = new Vector3(0, 1, 0);
        void Listed(string path, Vector3 position)
        {
            payload.bones.Add(new NativeMeshPayloadBone { path = path, localPosition = position, localRotation = Quaternion.identity, localScale = Vector3.one });
            payload.authoringPoseBones.Add(new NativeMeshPayloadAuthoringPoseBone { path = path, localRotationDelta = Quaternion.identity, localScaleMultiplier = Vector3.one });
        }
        Listed("Armature", Vector3.zero);
        Listed("Armature/Hips", hips.localPosition);
        Listed("FthrElbow", Vector3.zero);                       // another mesh's object
        Listed("Armature/Hips/Tip", new Vector3(0, .1f, 0));     // a bone nothing is skinned to
        Listed("Armature/Hips/Tail1", new Vector3(0, 0, -.1f));  // skinned: the mesh follows it
        Listed("Armature/Hips/Tail1/Tail2", new Vector3(0, 0, -.1f));
        var mesh = Own(new Mesh { name = "Body" });
        mesh.vertices = new[] { hips.position, hips.position + Vector3.right * .1f, hips.position + Vector3.up * .1f };
        mesh.triangles = new[] { 0, 1, 2 };
        mesh.boneWeights = new[] { new BoneWeight { boneIndex0 = 0, weight0 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 1 }, new BoneWeight { boneIndex0 = 2, weight0 = 1 } };
        mesh.bindposes = new[] { hips.worldToLocalMatrix * model.localToWorldMatrix, Matrix4x4.identity, Matrix4x4.identity };
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body", mesh = mesh,
            localRotation = Quaternion.identity, localScale = Vector3.one, rootBonePath = "Armature/Hips",
            bonePaths = new List<string> { "Armature/Hips", "Armature/Hips/Tail1", "Armature/Hips/Tail1/Tail2" } });

        var avatar = Own(new GameObject("Avatar"));
        avatar.AddComponent<MyCustomBase>();
        var avatarArmature = new GameObject("Armature").transform; avatarArmature.SetParent(avatar.transform, false);
        var avatarHips = new GameObject("Hips").transform; avatarHips.SetParent(avatarArmature, false); avatarHips.localPosition = new Vector3(0, .9f, 0);
        var body = new GameObject("Body"); body.transform.SetParent(avatar.transform, false);
        body.AddComponent<SkinnedMeshRenderer>();

        NativeMeshPayloadService.ApplyPayloadToAvatar(avatar.transform, payload);
        NativeMeshPayloadService.ApplyPayloadAuthoringPose(avatar.transform, payload);

        var warnings = Logged(LogType.Warning);
        CollectionAssert.IsEmpty(warnings.Where(m => m.Contains("FthrElbow") || m.Contains("'Tip'")), "Objects the version's meshes do not follow are not missed.");
        CollectionAssert.IsEmpty(warnings.Where(m => m.Contains("Could not resolve structural bone transform") || m.Contains("Could not resolve authoring pose transform")),
            "No warning per bone.");
        CollectionAssert.IsEmpty(warnings.Where(m => m.Contains("the version's meshes follow")), "Nothing the meshes follow is missing.");
        var tail = avatarHips.Find("Tail1");
        Assert.NotNull(tail, "A bone the version's mesh follows is added by MCB.");
        Assert.NotNull(tail.Find("Tail2"));
        Assert.AreEqual(new Vector3(0, 0, -.1f), tail.localPosition, "with the version's pose");
        Assert.AreEqual(new Vector3(0, 1, 0), avatarHips.localPosition, "The bones the avatar has still get the version's pose.");
    }

    // ---- 2. "Advanced mesh payload points to a source FBX that is not present in this project" ----

    private NativeMeshPayloadAsset SavedPayload(string sourcePath, string sourceHash)
    {
        var payload = ScriptableObject.CreateInstance<NativeMeshPayloadAsset>();
        payload.sourceFbxPath = sourcePath;
        payload.sourceFbxHash = sourceHash;
        var mesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", mesh = mesh });
        AssetDatabase.CreateAsset(payload, Folder + "/payload.asset");
        AssetDatabase.AddObjectToAsset(mesh, payload);
        AssetDatabase.SaveAssetIfDirty(payload);
        return payload;
    }

    private static string Model(string folder, string name)
    {
        if (!AssetDatabase.IsValidFolder(Folder + "/" + folder)) AssetDatabase.CreateFolder(Folder, folder);
        string path = Folder + "/" + folder + "/" + name;
        File.WriteAllText(path, "o Base\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        Assert.IsInstanceOf<ModelImporter>(AssetImporter.GetAtPath(path));
        return path;
    }

    [Test] public void ABaseModelInAnotherFolderIsFoundByItsNameAndContent()
    {
        string moved = Model("Moved", "IssueBase.obj");
        var payload = SavedPayload("Assets/CreatorsFolder/IssueBase.obj", ContentHash.Proof(moved));

        string found = AvatarSceneMeshProvenanceService.ModelPathOf(payload.renderers[0].mesh);

        Assert.AreEqual(moved, found);
        CollectionAssert.IsEmpty(Logged(LogType.Warning));
    }

    [Test] public void AMissingBaseModelIsSaidOnceNotOnEveryRefresh()
    {
        var payload = SavedPayload("Assets/CreatorsFolder/IssueGone.obj", "0123456789abcdef");
        for (int refresh = 0; refresh < 3; refresh++)
            Assert.IsNull(AvatarSceneMeshProvenanceService.ModelPathOf(payload.renderers[0].mesh));

        var warnings = Logged(LogType.Warning).Where(m => m.Contains("IssueGone.obj")).ToList();
        Assert.AreEqual(1, warnings.Count, string.Join("\n", warnings));
        StringAssert.Contains("import the base's original package from its creator", warnings[0]);
    }

    // ---- 3. Veins on Poiyomi Toon 8/9 ([ThryToggle(FINALPASS)] _DetailEnabled) and on locked materials ----

    private const string ShaderBody = @"
    Properties
    {
        _MainTex (""Main"", 2D) = ""white"" {}
        [HideInInspector][ThryToggle(MCB_ISSUE_DETAIL)]_DetailEnabled (""Enable"", Float) = 0
        [Toggle(MCB_ISSUE_OWN)]_OwnFeature (""Own feature"", Float) = 0
        _DetailNormalMap (""Detail Normal"", 2D) = ""bump"" {}
        _DetailNormalMapScale (""Intensity"", Range(0, 10)) = 1
    }
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature MCB_ISSUE_DETAIL
            #pragma shader_feature MCB_ISSUE_OWN
            #include ""UnityCG.cginc""
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            fixed4 frag() : SV_Target
            {
            #ifdef MCB_ISSUE_DETAIL
                return fixed4(1, 0, 0, 1);
            #else
                return fixed4(0, 1, 0, 1);
            #endif
            }
            ENDCG
        }
    }
}";

    internal const string PoiyomiLike = "MCBIssueTests/Poiyomi Like Toon", LockedPoiyomiLike = "Hidden/Locked/MCBIssueTests/Poiyomi Like Toon/1a2b3c";

    internal static Shader TestShader(string name, string file)
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "McbIssueTests");
        string path = Folder + "/" + file;
        File.WriteAllText(path, "Shader \"" + name + "\"\n{" + ShaderBody);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
        Assert.IsNotNull(shader);
        return shader;
    }

    internal static string VeinsTexture()
    {
        string path = Folder + "/veins.png";
        var texture = new Texture2D(4, 4);
        File.WriteAllBytes(path, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        return path;
    }

    private (MaterialService service, SkinnedMeshRenderer renderer, Material material) Avatar(Shader shader)
    {
        var material = new Material(shader) { name = "Body" };
        AssetDatabase.CreateAsset(material, Folder + "/" + shader.name.GetHashCode().ToString("x") + ".mat");
        var avatar = Own(new GameObject("Avatar"));
        var body = new GameObject("Body"); body.transform.SetParent(avatar.transform, false);
        var renderer = body.AddComponent<SkinnedMeshRenderer>();
        renderer.sharedMaterial = material;
        return (new MaterialService(avatar.transform), renderer, material);
    }

    [Test] public void VeinsSwitchOnTheKeywordOfTheShadersOwnDetailToggle()
    {
        var (service, renderer, material) = Avatar(TestShader(PoiyomiLike, "poiyomi-like.shader"));

        Assert.IsTrue(service.SetDetailNormalMap(renderer, VeinsTexture(), false));

        Assert.IsTrue(material.IsKeywordEnabled("MCB_ISSUE_DETAIL"), "Without it Poiyomi 8/9 compile no detail normal: the veins never show.");
        Assert.AreEqual(1f, material.GetFloat("_DetailEnabled"));
        CollectionAssert.IsEmpty(Logged(LogType.Error));
    }

    [Test] public void SwitchingVeinsOffTakesThemOffTheMaterialAsItWasBefore()
    {
        // What the Custom Veins switch does when turned off ("Failed to remove custom veins": the veins stayed).
        var (service, renderer, material) = Avatar(TestShader(PoiyomiLike, "poiyomi-like.shader"));
        Assert.IsTrue(service.SetDetailNormalMap(renderer, VeinsTexture(), false));
        Assert.IsNotNull(material.GetTexture("_DetailNormalMap"));

        Assert.IsTrue(service.RemoveDetailNormalMap(renderer, false));

        Assert.IsNull(material.GetTexture("_DetailNormalMap"));
        Assert.IsFalse(material.IsKeywordEnabled("MCB_ISSUE_DETAIL"));
        Assert.AreEqual(0f, material.GetFloat("_DetailEnabled"));
        Assert.IsFalse(MaterialService.HasVersionVeins(material));
    }

    [Test] public void SwitchingVeinsOffKeepsAFeatureThePersonSwitchedSince()
    {
        // The restore put the whole keyword list of before the install back: a feature switched on since went dark.
        var (service, renderer, material) = Avatar(TestShader(PoiyomiLike, "poiyomi-like.shader"));
        Assert.IsTrue(service.SetDetailNormalMap(renderer, VeinsTexture(), false));
        material.SetFloat("_OwnFeature", 1f);
        material.EnableKeyword("MCB_ISSUE_OWN");

        Assert.IsTrue(service.RemoveDetailNormalMap(renderer, false));

        Assert.IsFalse(material.IsKeywordEnabled("MCB_ISSUE_DETAIL"), "the veins' keyword goes back");
        Assert.IsTrue(material.IsKeywordEnabled("MCB_ISSUE_OWN"), "the person's own feature stays on");
        Assert.AreEqual(1f, material.GetFloat("_OwnFeature"));
    }

    [Test] public void SwitchingVeinsOffTakesThemOffEveryMaterialOfTheBody()
    {
        // Rexouium (Ultirex): one Body renderer, veins on its Body, Feathers and Misc materials. The switch's off goes through
        // the renderer's first material, then every other material still carrying the version's veins.
        var shader = TestShader(PoiyomiLike, "poiyomi-like.shader");
        var (service, renderer, body) = Avatar(shader);
        var feathers = new Material(shader) { name = "Feathers" };
        AssetDatabase.CreateAsset(feathers, Folder + "/feathers.mat");
        string veins = VeinsTexture();
        renderer.sharedMaterials = new[] { feathers };
        Assert.IsTrue(service.SetDetailNormalMap(renderer, veins, false));
        renderer.sharedMaterials = new[] { body };
        Assert.IsTrue(service.SetDetailNormalMap(renderer, veins, false));
        renderer.sharedMaterials = new[] { body, feathers };

        service.RemoveDetailNormalMap(renderer, false);
        service.RemoveVersionVeins();

        foreach (var material in new[] { body, feathers })
        {
            Assert.IsNull(material.GetTexture("_DetailNormalMap"), material.name + " keeps the veins");
            Assert.IsFalse(material.IsKeywordEnabled("MCB_ISSUE_DETAIL"), material.name);
            Assert.IsFalse(MaterialService.HasVersionVeins(material), material.name);
        }
    }

    [Test] public void ALockedMaterialIsNotGivenVeinsThatCouldNotShow()
    {
        TestShader(PoiyomiLike, "poiyomi-like.shader");
        var (service, renderer, material) = Avatar(TestShader(LockedPoiyomiLike, "poiyomi-like-locked.shader"));
        material.SetOverrideTag("OriginalShader", PoiyomiLike);
        Assert.IsTrue(service.IsMaterialLocked(material));

        Assert.IsFalse(service.SetDetailNormalMap(renderer, VeinsTexture(), false));

        Assert.IsNull(material.GetTexture("_DetailNormalMap"));
        CollectionAssert.IsEmpty(Logged(LogType.Error));
    }

    [Test] public void AGroupWithAMaterialThatCannotBeUnlockedKeepsEveryMaterialLocked()
    {
        UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
        TestShader(PoiyomiLike, "poiyomi-like.shader");
        var locked = TestShader(LockedPoiyomiLike, "poiyomi-like-locked.shader");
        var gone = TestShader("Hidden/Locked/MCBIssueTests/Gone/4d5e6f", "gone-locked.shader");
        var first = Own(new Material(locked) { name = "Body" });
        first.SetOverrideTag("OriginalShader", PoiyomiLike);
        var second = Own(new Material(gone) { name = "Hair" });
        second.SetOverrideTag("OriginalShader", "Qzx Vanished/Wqkj Zzyxq 4d5e6f 9g8h7j");
        var service = new MaterialService(Own(new GameObject("Avatar")).transform);

        Assert.IsFalse(service.UnlockAll(new[] { first, second }));

        Assert.AreSame(locked, first.shader, "The first material was unlocked although its group could not be.");
        Assert.AreSame(gone, second.shader);

        Assert.IsTrue(service.UnlockAll(new[] { first }));
        Assert.AreEqual(PoiyomiLike, first.shader.name);
    }

    [Test] public void TheVeinsSwitchIsSavedOffOnlyWhenTheVeinsAreGone()
    {
        bool had = EditorPrefs.HasKey(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY);
        bool was = EditorPrefs.GetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, true);
        try
        {
            EditorPrefs.SetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, true);
            Assert.AreEqual(CustomVeinsDrawer.VeinsRemoval.Failed, CustomVeinsDrawer.TurnOff(() => CustomVeinsDrawer.VeinsRemoval.Failed));
            Assert.IsTrue(EditorPrefs.GetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, true), "A failed unlock saved the switch as off.");

            CustomVeinsDrawer.TurnOff(() => CustomVeinsDrawer.VeinsRemoval.Removed);
            Assert.IsFalse(EditorPrefs.GetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, true));

            EditorPrefs.SetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, true);
            CustomVeinsDrawer.TurnOff(() => CustomVeinsDrawer.VeinsRemoval.Absent);
            Assert.IsFalse(EditorPrefs.GetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, true), "No veins to remove is no failure.");
        }
        finally
        {
            if (had) EditorPrefs.SetBool(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY, was);
            else EditorPrefs.DeleteKey(CustomVeinsDrawer.CUSTOM_VEINS_PREF_KEY);
        }
    }

    [Test] public void AModelImportedAfterItWasMissedIsFoundAndOneWithOtherBytesIsNot()
    {
        AvatarSceneMeshProvenanceService.ForgetMovedSources();
        try
        {
            string path = Folder + "/McbMovedBase7f.obj";
            File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            string hash = ContentHash.Proof(path);
            const string creatorsPath = "Assets/McbIssueTestsGone/McbMovedBase7f.obj";

            Assert.IsNull(AvatarSceneMeshProvenanceService.MovedSource(creatorsPath, hash), "Not imported yet: nothing to find.");

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.AreEqual(path, AvatarSceneMeshProvenanceService.MovedSource(creatorsPath, hash), "The miss was remembered after the buyer imported the model.");

            File.WriteAllText(path, "v 0 0 0\nv 2 0 0\nv 0 2 0\nf 1 2 3\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.IsNull(AvatarSceneMeshProvenanceService.MovedSource(creatorsPath, hash), "A model with other bytes was still taken for the source.");
        }
        finally
        {
            AvatarSceneMeshProvenanceService.ForgetMovedSources();
        }
    }

    // ---- 5. A version fetch started without a model ----

    [Test] public void NoModelPathFetchesNothingAndLogsNoError()
    {
        var result = AsyncVersionService.Instance.FetchVersionsAsync("", null, 1, useCache: true).GetAwaiter().GetResult();

        Assert.IsNotNull(result.error);
        CollectionAssert.IsEmpty(result.versions);
        CollectionAssert.IsEmpty(Logged(LogType.Error), "No '[ContentHash] File not found:' for a path that was never there.");
    }

    // ---- 6. The armature debug view's material ----

    [Test] public void TheArmatureDebugViewUsesThePackagesMaterial()
    {
        var avatar = Own(new GameObject("Avatar"));
        var armature = new GameObject("Armature").transform; armature.SetParent(avatar.transform, false);
        var hips = new GameObject("Hips").transform; hips.SetParent(armature, false);
        var spine = new GameObject("Spine").transform; spine.SetParent(hips, false); spine.localPosition = Vector3.up * .2f;
        var body = new GameObject("Body"); body.transform.SetParent(avatar.transform, false);
        var renderer = body.AddComponent<SkinnedMeshRenderer>();
        renderer.bones = new[] { hips, spine }; renderer.rootBone = hips;

        ArmatureMeshGenerator.Generate(avatar, ArmatureMeshGenerator.MeshType.Pyramid);

        var generated = avatar.transform.Find("ArmatureDebugMesh").GetComponent<SkinnedMeshRenderer>();
        Assert.AreEqual(AssetDatabase.LoadAssetAtPath<Material>("Packages/orbiters.mcb/debug/ArmatureDebugMaterial.mat"), generated.sharedMaterial);
        CollectionAssert.IsEmpty(Logged(LogType.Warning));
        if (generated.sharedMesh != null) Object.DestroyImmediate(generated.sharedMesh);
    }
}
