using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

public class CustomBodyMigrationTests
{
    const string Folder = "Assets/__McbCustomBodyTests";
    GameObject avatar, original;
    Mesh mesh, source;
    void Create()
    {
        Assert.That(AssetDatabase.IsValidFolder(Folder), Is.False);
        AssetDatabase.CreateFolder("Assets", "__McbCustomBodyTests");
        mesh = new Mesh { name = "Personal body", vertices = new[] { Vector3.zero }, subMeshCount = 1 };
        source = new Mesh { name = "Original body", vertices = new[] { Vector3.one }, subMeshCount = 1 };
        AssetDatabase.CreateAsset(mesh, Folder + "/custom.asset");
        AssetDatabase.CreateAsset(source, Folder + "/original.asset");
        avatar = Rig("Avatar", mesh); original = Rig("Original", source);
        avatar.AddComponent<MyCustomBase>();
        avatar.AddComponent<VRCAvatarDescriptor>();
        avatar.AddComponent<Animator>();
    }
    static GameObject Rig(string name, Mesh mesh)
    {
        var root = new GameObject(name);
        var bone = new GameObject("Bone"); bone.transform.SetParent(root.transform);
        var body = new GameObject("Body"); body.transform.SetParent(root.transform);
        var r = body.AddComponent<SkinnedMeshRenderer>(); r.sharedMesh = mesh;
        r.bones = new[] { bone.transform }; r.rootBone = bone.transform;
        return root;
    }
    List<LegacyMigrationService.Match> Matches() => new List<LegacyMigrationService.Match> {
        new LegacyMigrationService.Match { assetId = 7, legacyModelPath = AssetDatabase.GetAssetPath(mesh),
            legacyRelease = new LegacyMigrationService.Release { label = "Your custom body" } }
    };
    [TearDown] public void Dispose()
    {
        if (avatar != null) UnityEngine.Object.DestroyImmediate(avatar);
        if (original != null) UnityEngine.Object.DestroyImmediate(original);
        if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
    }
    [Test] public void NonOriginalModelAtBasePathIsCustomButKnownOriginalIsNot()
    {
        Create();
        var files = new[] { new ModelFileData { path = AssetDatabase.GetAssetPath(source), hash = ContentHash.Proof(AssetDatabase.GetAssetPath(source)) } };
        var paths = new[] { "Body" };
        Assert.That(LegacyMigrationService.UnregisteredBaseRenderers(avatar.transform, paths, new LegacyMigrationService.Cleanup(), Array.Empty<string>(), AssetDatabase.GetAssetPath(source), files).Count, Is.EqualTo(1));
        avatar.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh = source;
        Assert.That(LegacyMigrationService.UnregisteredBaseRenderers(avatar.transform, paths, new LegacyMigrationService.Cleanup(), Array.Empty<string>(), AssetDatabase.GetAssetPath(source), files), Is.Empty);
    }
    // The pose comes back from the version's pose ledger: restoring the original body leaves bones where they are.
    [Test] public void EmptyCleanupMigrationAndReturnRestorePersonalBodyAndLeaveThePose()
    {
        Create();
        var bone = avatar.transform.Find("Bone"); bone.localPosition = Vector3.up;
        var r = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
        LegacyMigrationService.Migrate(avatar.transform, Matches(), original);
        Assert.That(r.sharedMesh, Is.SameAs(source));
        Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal.migrated, Is.True);
        bone.localPosition = Vector3.down;
        LegacyMigrationService.RestoreOriginal(avatar.transform);
        Assert.That(r.sharedMesh, Is.SameAs(mesh));
        Assert.That(bone.localPosition, Is.EqualTo(Vector3.down));
        Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal.migrated, Is.False);
    }
    [Test] public void MissingBoneStopsBeforeChangingAnyRenderer()
    {
        Create(); avatar.transform.Find("Bone").name = "Other";
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationService.Migrate(avatar.transform, Matches(), original));
        Assert.That(avatar.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh, Is.SameAs(mesh));
        Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal?.migrated ?? false, Is.False);
    }
    [Test] public void MissingOriginalStopsBeforeDirectApplyWithAcceptedFilename()
    {
        Create(); bool applied = false;
        var e = Assert.Throws<InvalidOperationException>(() => {
            LegacyMigrationService.PlanCustomBody(avatar.transform, 7, new[] { new ModelFileData { path = "Assets/RequiredOriginal.fbx", hash = new string('0', 64) } }, new LegacyMigrationService.Match[0]);
            applied = true;
        });
        Assert.That(e.Message, Does.Contain("RequiredOriginal.fbx")); Assert.That(applied, Is.False);
        Assert.That(avatar.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh, Is.SameAs(mesh));
    }
    [Test] public void AppliedVersionSkipsPreparation()
    {
        Create(); var owner = avatar.GetComponent<MyCustomBase>(); owner.appliedCustomBaseAssetId = 7;
        Assert.That(LegacyMigrationService.PlanApply(McbSession.Detached(owner), 7, _ => Assert.Fail()).MoveNext(), Is.False);
    }

    // A release whose own FX moved the face with tracked values: the migration takes that out with the rest of its setup and
    // says so on the record (MCB's face tracking card offers to set face tracking up for the new body); a release that
    // leaves the face tracking alone records nothing, and going back clears it.
    [Test] public void MigrationRecordsFaceTrackingItTookOutWithTheReleaseSetup()
    {
        Create();
        var values = new[] { "v2/JawOpen", "v2/MouthSmileLeft", "v2/EyeLeftX" };
        var fx = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(Folder + "/FX.controller");
        foreach (string value in values) fx.AddParameter(value, AnimatorControllerParameterType.Float);
        fx.AddLayer("Face Tracking");
        var layer = fx.layers.Last();
        var tree = new UnityEditor.Animations.BlendTree { name = "Tracked", blendType = UnityEditor.Animations.BlendTreeType.Direct, hideFlags = HideFlags.HideInHierarchy };
        AssetDatabase.AddObjectToAsset(tree, fx);
        tree.children = values.Select(v => new UnityEditor.Animations.ChildMotion { directBlendParameter = v, timeScale = 1, motion = new AnimationClip() }).ToArray();
        layer.stateMachine.AddState("Tracked").motion = tree;
        var parameters = ScriptableObject.CreateInstance<VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters>();
        parameters.parameters = values.Select(v => new VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters.Parameter { name = v, valueType = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters.ValueType.Float }).ToArray();
        AssetDatabase.CreateAsset(parameters, Folder + "/Parameters.asset");
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        descriptor.customizeAnimationLayers = true; descriptor.customExpressions = true; descriptor.expressionParameters = parameters;
        descriptor.baseAnimationLayers = new[] { new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.FX, animatorController = fx } };
        Assert.That(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(avatar.transform), Is.Not.Empty, "the avatar's own FX is a face tracking setup");
        var matches = Matches();
        matches[0].legacyRelease.cleanup = new LegacyMigrationService.Cleanup { layers = new List<string> { "Face Tracking" }, parameters = values.ToList() };
        bool hadFolder = AssetDatabase.IsValidFolder(LegacyMigrationService.MigratedFolder);
        var before = new HashSet<string>(hadFolder ? AssetDatabase.GetSubFolders(LegacyMigrationService.MigratedFolder) : new string[0]);
        try
        {
            LegacyMigrationService.Migrate(avatar.transform, matches, original);
            Assert.That(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(avatar.transform), Is.Empty);
            Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal.faceTrackingTakenOut, Is.True);
            LegacyMigrationService.RestoreOriginal(avatar.transform);
            Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal?.faceTrackingTakenOut ?? false, Is.False);
            Assert.That(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(avatar.transform), Is.Not.Empty, "going back brings the release's face tracking back");
            // A release whose cleanup leaves the face tracking alone.
            matches[0].legacyRelease.cleanup = new LegacyMigrationService.Cleanup();
            LegacyMigrationService.Migrate(avatar.transform, matches, original);
            Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal.faceTrackingTakenOut, Is.False);
        }
        finally
        {
            if (AssetDatabase.IsValidFolder(LegacyMigrationService.MigratedFolder))
                foreach (string made in AssetDatabase.GetSubFolders(LegacyMigrationService.MigratedFolder).Where(f => !before.Contains(f))) AssetDatabase.DeleteAsset(made);
            if (!hadFolder && AssetDatabase.IsValidFolder(LegacyMigrationService.MigratedFolder)) AssetDatabase.DeleteAsset(LegacyMigrationService.MigratedFolder);
        }
    }

    [Test] public void UnsavedCustomMeshCannotReachDirectInstall()
    {
        Create(); var unsaved = new Mesh();
        try {
            avatar.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh = unsaved;
            var custom = LegacyMigrationService.UnregisteredBaseRenderers(avatar.transform,
                new[] { "Body" }, new LegacyMigrationService.Cleanup(), Array.Empty<string>(), "original.fbx", Array.Empty<ModelFileData>());
            Assert.That(custom.Select(c => c.model), Is.EqualTo(new[] { "" }), "a scene-only body is a custom body to migrate");
            Assert.That(avatar.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh, Is.SameAs(unsaved));
        } finally { UnityEngine.Object.DestroyImmediate(unsaved); }
    }
}
