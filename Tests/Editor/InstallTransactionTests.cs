using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

// Custom body migration inside the install: only when needed, atomic, and going back writes only what was recorded.
public class InstallTransactionTests
{
    const string Folder = "Assets/__McbInstallTransactionTests";
    GameObject avatar, original;
    Mesh mesh, source;

    void Create()
    {
        Assert.That(AssetDatabase.IsValidFolder(Folder), Is.False);
        AssetDatabase.CreateFolder("Assets", "__McbInstallTransactionTests");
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

    [TearDown] public void Dispose()
    {
        if (avatar != null) UnityEngine.Object.DestroyImmediate(avatar);
        if (original != null) UnityEngine.Object.DestroyImmediate(original);
        if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
    }

    // 1. A body whose model file is named like an original is stock: no server answer, no hashing needed.
    [Test] public void StockBodyIsKnownWithoutTheServerOrHashing()
    {
        Create();
        var owner = avatar.GetComponent<MyCustomBase>();
        owner.baseFbxFiles = new System.Collections.Generic.List<GameObject> { original };
        var byName = new[] { new ModelFileData { path = "Assets/Somewhere/custom.asset", hash = new string('0', 64) } };
        Assert.That(LegacyMigrationService.HasCustomBaseRenderers(owner, avatar.transform, byName), Is.False);
        var other = new[] { new ModelFileData { path = "Assets/Somewhere/RexouiumOriginal.fbx", hash = new string('0', 64) } };
        Assert.That(LegacyMigrationService.HasCustomBaseRenderers(owner, avatar.transform, other), Is.True);
    }

    // 3. A failure after the migration started puts the body, its record and the files back.
    [Test] public void FailureAfterMigrationPutsTheBodyBack()
    {
        Create();
        var renderer = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
        var sceneBody = new Mesh { name = "Scene body", vertices = new[] { Vector3.up }, subMeshCount = 1 };
        renderer.sharedMesh = sceneBody;
        renderer.sharedMaterials = new Material[] { null };
        var matches = new System.Collections.Generic.List<LegacyMigrationService.Match> { new LegacyMigrationService.Match { assetId = 7, legacyModelPath = "",
            legacyRelease = new LegacyMigrationService.Release { label = "Your custom body" } } };
        bool hadFolder = AssetDatabase.IsValidFolder(LegacyMigrationService.MigratedFolder);
        int filesBefore = hadFolder ? Directory.GetFiles(LegacyMigrationService.MigratedFolder, "*", SearchOption.AllDirectories).Length : 0;
        var transaction = AvatarTransaction.Begin(avatar.transform, "Install test");
        try
        {
            LegacyMigrationService.Migrate(avatar.transform, matches, original);
            Assert.That(renderer.sharedMesh, Is.SameAs(source));
            Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal.renderers[0].savedMesh, Is.Not.Null, "a scene-only body is saved");
            transaction.Fail();
        }
        finally { transaction.End(); }
        Assert.That(renderer.sharedMesh, Is.SameAs(sceneBody));
        Assert.That(renderer.sharedMaterials, Is.EqualTo(new Material[] { null }));
        Assert.That(avatar.GetComponent<MyCustomBase>().legacyOriginal?.migrated ?? false, Is.False);
        int filesAfter = AssetDatabase.IsValidFolder(LegacyMigrationService.MigratedFolder)
            ? Directory.GetFiles(LegacyMigrationService.MigratedFolder, "*", SearchOption.AllDirectories).Length : 0;
        Assert.That(filesAfter, Is.EqualTo(filesBefore));
        UnityEngine.Object.DestroyImmediate(sceneBody);
    }

    // 4. A record without the descriptor's state leaves descriptor and Animator alone; empty material slots stay empty.
    [Test] public void RecordWithoutAvatarStateLeavesTheDescriptorAndKeepsEmptySlots()
    {
        Create();
        var renderer = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
        var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        descriptor.expressionsMenu = menu;
        var owner = avatar.GetComponent<MyCustomBase>();
        owner.legacyOriginal = new LegacyOriginal { migrated = true, label = "Old release", renderers = { new LegacyRendererState {
            renderer = renderer, name = "Body", mesh = mesh, bones = renderer.bones, rootBone = renderer.rootBone, materials = new Material[] { null } } } };
        renderer.sharedMesh = source;
        renderer.sharedMaterials = new[] { new Material(Shader.Find("Standard")) };
        try
        {
            Assert.That(LegacyMigrationService.RestoreOriginal(avatar.transform), Is.EqualTo("Old release"));
            Assert.That(descriptor.expressionsMenu, Is.SameAs(menu));
            Assert.That(renderer.sharedMesh, Is.SameAs(mesh));
            Assert.That(renderer.sharedMaterials, Is.EqualTo(new Material[] { null }));
        }
        finally { UnityEngine.Object.DestroyImmediate(menu); }
    }

    // 4. Only slots that still hold MCB's copies go back; a slot the person changed since stays.
    [Test] public void OnlySlotsStillHoldingMcbsCopiesGoBack()
    {
        Create();
        var originalMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>(); var copyMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
        var originalParameters = ScriptableObject.CreateInstance<VRCExpressionParameters>(); var copyParameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
        var chosen = ScriptableObject.CreateInstance<VRCExpressionParameters>();
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        descriptor.expressionsMenu = copyMenu; descriptor.expressionParameters = chosen;
        var owner = avatar.GetComponent<MyCustomBase>();
        owner.legacyOriginal = new LegacyOriginal { migrated = true, hasAvatarState = true, label = "Old release",
            assets = { new LegacyAssetSwap { original = originalMenu, copy = copyMenu }, new LegacyAssetSwap { original = originalParameters, copy = copyParameters } } };
        try
        {
            LegacyMigrationService.RestoreOriginal(avatar.transform);
            Assert.That(descriptor.expressionsMenu, Is.SameAs(originalMenu));
            Assert.That(descriptor.expressionParameters, Is.SameAs(chosen));
        }
        finally { foreach (var o in new UnityEngine.Object[] { originalMenu, copyMenu, originalParameters, copyParameters, chosen }) UnityEngine.Object.DestroyImmediate(o); }
    }

    // 2. With no original in the lookup, the answer is immediate and names the accepted file.
    [Test] public void MissingOriginalAnswersAtOnceNamingTheFile()
    {
        Create();
        LegacyMigrationService.HiddenFromOriginalLookup = path => true;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<InvalidOperationException>(() => LegacyMigrationService.PlanCustomBody(avatar.transform, 7,
                new[] { new ModelFileData { path = "Assets/Base/RexouiumOriginal.fbx", hash = new string('0', 64) } }, new LegacyMigrationService.Match[0]));
            Assert.That(watch.ElapsedMilliseconds, Is.LessThan(2000));
            Assert.That(error.Message, Does.Contain("RexouiumOriginal.fbx").And.Contain("Nothing was changed"));
        }
        finally { LegacyMigrationService.HiddenFromOriginalLookup = null; }
    }

    // The tester's case: Undo then Redo of an install brought the body back but not the installed version, nor what was
    // written without a record of its own (bounds worked out again, the list of what the install created): the build then
    // took the avatar for one without a version. Unity's Redo of a step that creates objects drops such writes. The step's Redo ends exactly where the step left the avatar, and its Undo
    // exactly where it began, however often.
    [Test] public void UndoAndRedoOfAnInstallGiveTheWholeStateEveryTime()
    {
        Create();
        var owner = avatar.GetComponent<MyCustomBase>();
        var renderer = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
        var bone = avatar.transform.Find("Bone");
        string State() => EditorJsonUtility.ToJson(owner) + EditorJsonUtility.ToJson(renderer) + EditorJsonUtility.ToJson(bone);
        string before = State();
        var transaction = AvatarTransaction.Begin(avatar.transform, "Install test");
        try
        {
            Undo.RecordObject(bone, "Install test");
            bone.localPosition = new Vector3(0.1f, 0.2f, 0.3f);
            Undo.FlushUndoRecordObjects();
            // A bone the install adds: with an object created in the step, Unity's Redo did not bring back what follows.
            var added = new GameObject("Added");
            Undo.RegisterCreatedObjectUndo(added, "Install test");
            Undo.SetTransformParent(added.transform, bone, "Install test");
            // Written without a record, after the records above were taken.
            owner.appliedCustomBaseAssetId = 7;
            owner.appliedCustomBaseVersionString = "5.0.0";
            owner.appliedUnits = new AppliedUnits { factor = 0.01f, armaturePath = "Bone", armature = bone };
            owner.nativeMeshGeneratedBones.Add(added);
            renderer.localBounds = new Bounds(Vector3.one, Vector3.one * 2);
            bone.localScale = new Vector3(1f, 0.9999998f, 1f);
            Undo.RecordObject(owner, "Install test");
            owner.modeChoices.Add(new ModeChoice { assetId = 7 });
        }
        finally { transaction.End(); }
        string after = State();
        Assert.That(after, Is.Not.EqualTo(before));
        for (int round = 0; round < 2; round++)
        {
            Undo.PerformUndo();
            Assert.That(State(), Is.EqualTo(before), "undo " + round);
            Assert.That(NativeMeshPayloadService.UnitsOf(avatar.transform).units, Is.Null);
            Undo.PerformRedo();
            Assert.That(State(), Is.EqualTo(after), "redo " + round);
            Assert.That(NativeMeshPayloadService.UnitsOf(avatar.transform).units.factor, Is.EqualTo(0.01f));
        }
        Undo.PerformUndo();
    }

    // Two avatars alike: Armature/Hips with two children named the same, and Body.
    static GameObject Twin(string name)
    {
        var root = new GameObject(name);
        root.AddComponent<VRCAvatarDescriptor>();
        var armature = new GameObject("Armature").transform; armature.SetParent(root.transform, false);
        var hips = new GameObject("Hips").transform; hips.SetParent(armature, false);
        for (int i = 0; i < 2; i++) { var twin = new GameObject("Toe").transform; twin.SetParent(hips, false); }
        var body = new GameObject("Body"); body.transform.SetParent(root.transform, false);
        body.AddComponent<SkinnedMeshRenderer>();
        root.AddComponent<MyCustomBase>();
        return root;
    }

    // The tester's case: My Custom Base's values copied from an installed avatar and pasted on its duplicate. Every
    // object it remembers was the first avatar's, and going back on the duplicate removed objects from the first one.
    // They become the duplicate's own objects at the same places (children of the same name in their order); the first
    // avatar is not touched; the units of the build read the duplicate's armature.
    [Test] public void PastedValuesPointAtThisAvatarsOwnObjects()
    {
        var first = Twin("First"); var second = Twin("Second");
        try
        {
            var source = first.GetComponent<MyCustomBase>();
            var hips = first.transform.Find("Armature/Hips");
            source.nativeMeshGeneratedBones.Add(hips.GetChild(1).gameObject);
            source.appliedUnits = new AppliedUnits { factor = 0.01f, armaturePath = "Armature", armature = first.transform.Find("Armature") };
            source.modeOriginalShapes.Add(new ModeOriginalShape { target = first.GetComponentInChildren<SkinnedMeshRenderer>(), name = "Shape" });
            source.poseLedger.entries.Add(new PoseLedgerEntry { transform = hips });
            string sourceBefore = EditorJsonUtility.ToJson(source);
            var pasted = second.GetComponent<MyCustomBase>();
            Assert.That(UnityEditorInternal.ComponentUtility.CopyComponent(source), Is.True);
            Assert.That(UnityEditorInternal.ComponentUtility.PasteComponentValues(pasted), Is.True);
            Assert.That(pasted.appliedUnits.armature, Is.SameAs(first.transform.Find("Armature")), "pasted as the first avatar's");
            Assert.That(NativeMeshPayloadService.UnitsOf(second.transform).armature, Is.SameAs(second.transform.Find("Armature")), "the build reads its own");

            Assert.That(OwnReferences.Adopt(pasted), Is.EqualTo(4));
            var ownHips = second.transform.Find("Armature/Hips");
            Assert.That(pasted.nativeMeshGeneratedBones.Single(), Is.SameAs(ownHips.GetChild(1).gameObject), "the second of the two");
            Assert.That(pasted.appliedUnits.armature, Is.SameAs(second.transform.Find("Armature")));
            Assert.That(pasted.modeOriginalShapes.Single().target, Is.SameAs(second.GetComponentInChildren<SkinnedMeshRenderer>()));
            Assert.That(pasted.poseLedger.entries.Single().transform, Is.SameAs(ownHips));
            Assert.That(EditorJsonUtility.ToJson(source), Is.EqualTo(sourceBefore), "the first avatar's record is not touched");
            Assert.That(OwnReferences.Adopt(pasted), Is.EqualTo(0), "nothing left to take over");
        }
        finally { UnityEngine.Object.DestroyImmediate(first); UnityEngine.Object.DestroyImmediate(second); }
    }

    // Pasted from an avatar this one does not match: nothing is changed and the person is told what to do.
    [Test] public void PastedValuesThisAvatarHasNoPlaceForChangeNothing()
    {
        var first = Twin("First"); var second = Twin("Second");
        try
        {
            UnityEngine.Object.DestroyImmediate(second.transform.Find("Armature/Hips").GetChild(1).gameObject);
            var source = first.GetComponent<MyCustomBase>();
            source.nativeMeshGeneratedBones.Add(first.transform.Find("Armature/Hips").GetChild(1).gameObject);
            source.poseLedger.entries.Add(new PoseLedgerEntry { transform = first.transform.Find("Armature/Hips") });
            var pasted = second.GetComponent<MyCustomBase>();
            UnityEditorInternal.ComponentUtility.CopyComponent(source);
            UnityEditorInternal.ComponentUtility.PasteComponentValues(pasted);
            string before = EditorJsonUtility.ToJson(pasted);
            var error = Assert.Throws<InvalidOperationException>(() => OwnReferences.Adopt(pasted));
            Assert.That(error.Message, Does.Contain("'First'").And.Contain("Armature/Hips/Toe").And.Contain("Nothing was changed").And.Contain("Ctrl+D"));
            Assert.That(EditorJsonUtility.ToJson(pasted), Is.EqualTo(before));
        }
        finally { UnityEngine.Object.DestroyImmediate(first); UnityEngine.Object.DestroyImmediate(second); }
    }

    // The tester's case: the avatar stands on a display stand that is its body's root bone, with a light beside it that
    // skins part of the body and a renderer beside it whose shapes a mode set. Going back replaced the stand with the
    // avatar's root: anything outside the avatar was taken for a paste. Only what lies under another avatar is: the stand,
    // the light and the renderer are the person's and stay as recorded, while one object of another avatar is still taken
    // over, and the build reads the record as this avatar's.
    [Test] public void ObjectsAboveOrBesideTheAvatarThatAreNoAvatarsStayAsRecorded()
    {
        var other = Twin("Other");
        var stand = new GameObject("Display stand");
        try
        {
            var avatar = Twin("Avatar"); avatar.transform.SetParent(stand.transform, false);
            var light = new GameObject("Light").transform; light.SetParent(stand.transform, false);
            var beside = new GameObject("Sign").AddComponent<SkinnedMeshRenderer>(); beside.transform.SetParent(stand.transform, false);
            var owner = avatar.GetComponent<MyCustomBase>();
            var body = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
            owner.appliedUnits = new AppliedUnits { factor = 0.01f, armaturePath = "Armature", armature = avatar.transform.Find("Armature") };
            owner.poseLedger.renderers.Add(new PoseLedgerRenderer { renderer = body, rootBone = stand.transform, bones = new[] { avatar.transform.Find("Armature/Hips"), light } });
            owner.modeOriginalShapes.Add(new ModeOriginalShape { target = beside, name = "Shape" });
            owner.poseLedger.entries.Add(new PoseLedgerEntry { transform = other.transform.Find("Armature/Hips") });

            Assert.That(OwnReferences.Adopt(owner), Is.EqualTo(1), "only the other avatar's object");
            Assert.That(owner.poseLedger.entries.Single().transform, Is.SameAs(avatar.transform.Find("Armature/Hips")));
            var renderer = owner.poseLedger.renderers.Single();
            Assert.That(renderer.rootBone, Is.SameAs(stand.transform), "the stand above the avatar");
            Assert.That(renderer.bones[1], Is.SameAs(light), "the light beside it");
            Assert.That(owner.modeOriginalShapes.Single().target, Is.SameAs(beside), "the renderer beside it");
            Assert.That(OwnReferences.Own(avatar.transform, stand.transform), Is.SameAs(stand.transform));
            Assert.DoesNotThrow(() => OwnReferences.Verify(owner));
            Assert.That(NativeMeshPayloadService.UnitsOf(avatar.transform).armature, Is.SameAs(avatar.transform.Find("Armature")));
        }
        finally { UnityEngine.Object.DestroyImmediate(other); UnityEngine.Object.DestroyImmediate(stand); }
    }

    // The tester's case: an outfit worn on the avatar carries an avatar descriptor of its own (a prefab made as an avatar),
    // and its Shirt is a renderer the version changed. Going back took the Shirt for another avatar's object and refused.
    // Everything under this avatar's root is this avatar's, whatever its objects carry.
    [Test] public void AnOutfitWithItsOwnDescriptorOnTheAvatarIsTheAvatars()
    {
        var avatar = Twin("Avatar");
        try
        {
            var outfit = new GameObject("Outfit"); outfit.transform.SetParent(avatar.transform, false);
            outfit.AddComponent<VRCAvatarDescriptor>();
            var shirt = new GameObject("Shirt").AddComponent<SkinnedMeshRenderer>(); shirt.transform.SetParent(outfit.transform, false);
            var owner = avatar.GetComponent<MyCustomBase>();
            owner.poseLedger.renderers.Add(new PoseLedgerRenderer { renderer = shirt, rootBone = avatar.transform.Find("Armature/Hips") });
            owner.modeOriginalObjects.Add(new ModeOriginalObject { target = outfit, active = true });
            Assert.DoesNotThrow(() => OwnReferences.Verify(owner));
            Assert.That(OwnReferences.Adopt(owner), Is.EqualTo(0));
            Assert.That(owner.poseLedger.renderers.Single().renderer, Is.SameAs(shirt));
            Assert.That(OwnReferences.Own(avatar.transform, shirt), Is.SameAs(shirt));
        }
        finally { UnityEngine.Object.DestroyImmediate(avatar); }
    }
}
