using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

public class PoseLedgerTests
{
    private readonly List<Object> owned = new List<Object>();

    [TearDown] public void Dispose()
    {
        foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
        owned.Clear();
        string folder = VersionPoseLedgerService.ReboundFolder + "/PoseLedgerTestAvatar";
        if (AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
    }

    private GameObject Own(GameObject go) { owned.Add(go); return go; }

    private static Transform Child(Transform parent, string name, Vector3 position)
    {
        var t = new GameObject(name).transform; t.SetParent(parent, false); t.localPosition = position; return t;
    }

    // Model: Armature/Hips/{Leg, Tail}. Avatar: the same, posed by the person (Tail turned, Hips raised).
    private (GameObject model, GameObject avatar, MyCustomBase owner) Rig()
    {
        var model = Own(new GameObject("Model"));
        var mh = Child(Child(model.transform, "Armature", Vector3.zero), "Hips", Vector3.up);
        Child(mh, "Leg", Vector3.left); Child(mh, "Tail", Vector3.back);
        var avatar = Own(new GameObject("Avatar"));
        var owner = avatar.AddComponent<MyCustomBase>();
        var hips = Child(Child(avatar.transform, "Armature", Vector3.zero), "Hips", Vector3.up + new Vector3(0, .03f, 0));
        Child(hips, "Leg", Vector3.left);
        Child(hips, "Tail", Vector3.back).localRotation = Quaternion.Euler(10, 0, 0);
        return (model, avatar, owner);
    }

    [Test] public void InstallKeepsThePersonsPoseAndGoingBackIsExact()
    {
        var (model, avatar, owner) = Rig();
        var hips = avatar.transform.Find("Armature/Hips"); var tail = hips.Find("Tail"); var leg = hips.Find("Leg");
        var before = avatar.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => (t.parent, t.GetSiblingIndex(), t.localPosition, t.localRotation, t.localScale));
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        // The install: every bone to the model rest, then the version moves the leg under a new bone and lengthens it.
        hips.localPosition = Vector3.up; tail.localRotation = Quaternion.identity;
        var top = new GameObject("Top").transform; top.SetParent(hips, false); leg.SetParent(top, false); leg.localPosition = Vector3.left * 2;
        VersionPoseLedgerService.CarryPose(snapshot);
        Assert.That(tail.localRotation, Is.EqualTo(Quaternion.Euler(10, 0, 0)), "a bone the version left at rest ends at the person's pose");
        Assert.That(hips.localPosition, Is.EqualTo(Vector3.up + new Vector3(0, .03f, 0)));
        Assert.That(leg.localPosition, Is.EqualTo(Vector3.left * 2), "an unposed bone the version changed keeps the version's pose");
        VersionPoseLedgerService.Record(owner, snapshot);
        Assert.That(owner.poseLedger.recorded, Is.True);
        // The person turns the tail further while the version is on.
        tail.localRotation = tail.localRotation * Quaternion.Euler(0, 5, 0);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        // The reset machinery: the version's bone goes, every bone to the model rest.
        leg.SetParent(hips, false); Object.DestroyImmediate(top.gameObject); leg.localPosition = Vector3.left; hips.localPosition = Vector3.up; tail.localRotation = Quaternion.identity;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        foreach (var pair in before.Where(p => p.Key != tail))
        {
            Assert.That(pair.Key.parent, Is.SameAs(pair.Value.Item1), pair.Key.name);
            Assert.That(pair.Key.GetSiblingIndex(), Is.EqualTo(pair.Value.Item2), pair.Key.name);
            Assert.That(pair.Key.localPosition, Is.EqualTo(pair.Value.Item3), pair.Key.name);
            Assert.That(pair.Key.localRotation, Is.EqualTo(pair.Value.Item4), pair.Key.name);
        }
        Assert.That(Quaternion.Angle(tail.localRotation, Quaternion.Euler(10, 0, 0) * Quaternion.Euler(0, 5, 0)), Is.LessThan(0.01f), "the edit made while installed is kept");
        Assert.That(owner.poseLedger.recorded, Is.False);
    }

    // A centimetre model (armature at 100) whose avatar the person rescaled with its bones (armature at 1, every bone's
    // position 100 times larger: the same body). The install restores the base in the person's units: nothing of theirs
    // changes size (a collider on the head kept 31.25 mm, not 3.125 m), and their pose is carried as on any avatar.
    [Test] public void AnArmatureRescaledWithItsBonesKeepsItsSizeThroughAnInstall()
    {
        var model = Own(new GameObject("Model"));
        var modelArmature = Child(model.transform, "Armature", Vector3.zero); modelArmature.localScale = Vector3.one * 100;
        var mh = Child(modelArmature, "Hips", new Vector3(0, .01f, 0));
        Child(mh, "Leg", new Vector3(-.01f, 0, 0)); Child(mh, "Tail", new Vector3(0, 0, -.01f)); Child(mh, "Head", new Vector3(0, .008f, 0));
        var avatar = Own(new GameObject("Avatar"));
        var armature = Child(avatar.transform, "Armature", Vector3.zero);
        var hips = Child(armature, "Hips", new Vector3(0, 1, 0));
        Child(hips, "Leg", new Vector3(-1, 0, 0));
        var tail = Child(hips, "Tail", new Vector3(0, 0, -1)); tail.localRotation = Quaternion.Euler(10, 0, 0);
        var head = Child(hips, "Head", new Vector3(0, .8f, 0));
        var collider = head.gameObject.AddComponent<SphereCollider>(); collider.radius = .03125f;
        float Radius() => collider.radius * head.lossyScale.x;
        var headPlace = head.position;
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        Assert.That(snapshot.reference.Count, Is.EqualTo(5), string.Join("; ", snapshot.referenceNotes));
        Assert.That(snapshot.referenceNotes.Single(), Does.Contain("1 adjusted"), "only the tail the person turned");
        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, model.transform), Is.EqualTo(5));
        Assert.That(armature.localScale, Is.EqualTo(Vector3.one), "the person's armature scale");
        Assert.That(hips.localPosition, Is.EqualTo(new Vector3(0, .01f, 0) * 100f), "the base's rest in the person's units");
        Assert.That(tail.localRotation, Is.EqualTo(Quaternion.identity));
        Assert.That(Radius(), Is.EqualTo(.03125f).Within(1e-7f), "while installed");
        VersionPoseLedgerService.CarryPose(snapshot);
        Assert.That(Quaternion.Angle(tail.localRotation, Quaternion.Euler(10, 0, 0)), Is.LessThan(1e-3f), "the person's pose");
        Assert.That(Vector3.Distance(head.position, headPlace), Is.LessThan(1e-5f));
        Assert.That(Radius(), Is.EqualTo(.03125f).Within(1e-7f));
    }

    // A copy of the body worn as a garment (the model's body mesh on a second renderer, skinned to the same bones): the
    // version replaces the model's renderers only, so the copy is the person's and keeps its shape like any clothing (on a
    // posed Jax it moved up to 4.7 mm while installed, on a metre Digi too).
    [Test] public void ACopyOfTheBodyWornAsAGarmentKeepsItsShape()
    {
        const string path = "Packages/orbiters.toolkit/Tests/Editor/Fixtures/BlenderSkinned.fbx";
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (model == null) Assert.Ignore("Orbiters Toolkit's test model is not in this project.");
        var avatar = Own(Object.Instantiate(model)); avatar.name = "PoseLedgerTestAvatar";
        var body = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
        var garment = new GameObject("Garment").AddComponent<SkinnedMeshRenderer>();
        garment.transform.SetParent(avatar.transform, false);
        garment.sharedMesh = body.sharedMesh; garment.bones = body.bones; garment.rootBone = body.rootBone;
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        Assert.That(snapshot.ownRenderers.Contains(body), Is.True, "the model's body is the version's");
        Assert.That(snapshot.ownRenderers.Contains(garment), Is.False, "the copy is the person's");
        // The version's skeleton moves a bone.
        body.bones.Last(b => b != null).localPosition += Vector3.up * .01f;
        Assert.That(VersionPoseLedgerService.RebindClothing(snapshot), Is.EqualTo(1), "the garment only");
        Assert.That(garment.sharedMesh, Is.Not.SameAs(body.sharedMesh), "a rebound copy");
    }

    // The editor evaluates constraints only at moments of its own (never while it is in the background): MCB lets the
    // engine evaluate them, so every kind ends where Unity holds it, offsets, single axes and up objects included, and a
    // chain settles whatever its order.
    [Test] public void EachUnityConstraintKindEndsWhereTheEngineHoldsIt()
    {
        var root = Own(new GameObject("Avatar")).transform;
        var source = Child(root, "Source", new Vector3(1, 2, 3));
        source.rotation = Quaternion.Euler(30, 40, 50); source.localScale = new Vector3(2, 3, 4);
        UnityEngine.Animations.ConstraintSource From(Transform t) => new UnityEngine.Animations.ConstraintSource { sourceTransform = t, weight = 1 };
        var place = Child(root, "Place", new Vector3(0, 5, 0)).gameObject.AddComponent<UnityEngine.Animations.PositionConstraint>();
        place.AddSource(From(source)); place.translationAxis = UnityEngine.Animations.Axis.X; place.translationOffset = new Vector3(.5f, 0, 0);
        place.locked = true; place.constraintActive = true;
        var turn = Child(root, "Turn", Vector3.zero).gameObject.AddComponent<UnityEngine.Animations.RotationConstraint>();
        turn.AddSource(From(source)); turn.rotationOffset = new Vector3(3, 5, 0); turn.locked = true; turn.constraintActive = true;
        var size = Child(root, "Size", Vector3.zero).gameObject.AddComponent<UnityEngine.Animations.ScaleConstraint>();
        size.AddSource(From(source)); size.scalingAxis = UnityEngine.Animations.Axis.X; size.locked = true; size.constraintActive = true;
        // A chain: Leg follows Mid, which follows the source with offsets.
        var leg = Child(root, "Leg", Vector3.zero); var mid = Child(root, "Mid", Vector3.zero);
        void ParentTo(Transform t, Transform to, Vector3 offset, Vector3 turnOffset)
        {
            var parent = t.gameObject.AddComponent<UnityEngine.Animations.ParentConstraint>();
            int index = parent.AddSource(From(to));
            parent.SetTranslationOffset(index, offset); parent.SetRotationOffset(index, turnOffset); parent.locked = true; parent.constraintActive = true;
        }
        ParentTo(leg, mid, Vector3.zero, new Vector3(0, 0, 10)); ParentTo(mid, source, new Vector3(0, 0, .1f), Vector3.zero);
        var aim = Child(root, "Aim", new Vector3(-1, 0, 0)).gameObject.AddComponent<UnityEngine.Animations.AimConstraint>();
        aim.AddSource(From(leg)); aim.aimVector = Vector3.forward; aim.upVector = Vector3.up; aim.worldUpType = UnityEngine.Animations.AimConstraint.WorldUpType.SceneUp;
        aim.locked = true; aim.constraintActive = true;
        var upObject = Child(root, "UpObject", new Vector3(1, 0, 1));
        var look = Child(root, "Look", new Vector3(1, 0, 0)).gameObject.AddComponent<UnityEngine.Animations.LookAtConstraint>();
        look.AddSource(From(leg)); look.useUpObject = true; look.worldUpObject = upObject; look.locked = true; look.constraintActive = true;
        var rolled = Child(root, "Rolled", new Vector3(0, 0, -1)).gameObject.AddComponent<UnityEngine.Animations.LookAtConstraint>();
        rolled.AddSource(From(source)); rolled.roll = 30; rolled.locked = true; rolled.constraintActive = true;

        Assert.That(ConstraintEvaluation.Settle(root).Count, Is.EqualTo(8), "every constrained object");
        Assert.That(Vector3.Distance(place.transform.position, new Vector3(1.5f, 5, 0)), Is.LessThan(1e-5f), "X only, with its offset");
        Assert.That(Quaternion.Angle(turn.transform.rotation, source.rotation * Quaternion.Euler(3, 5, 0)), Is.LessThan(1e-3f), "rotation offset after the source's");
        Assert.That(Vector3.Distance(size.transform.lossyScale, new Vector3(2, 1, 1)), Is.LessThan(1e-5f), "X only");
        Assert.That(Vector3.Distance(mid.position, source.position + source.rotation * new Vector3(0, 0, .1f)), Is.LessThan(1e-5f), "offset in the source's rotation");
        Assert.That(Vector3.Distance(leg.position, mid.position), Is.LessThan(1e-5f), "the chain, whatever its order");
        Assert.That(Quaternion.Angle(leg.rotation, mid.rotation * Quaternion.Euler(0, 0, 10)), Is.LessThan(1e-3f));
        Assert.That((aim.transform.forward - (leg.position - aim.transform.position).normalized).magnitude, Is.LessThan(1e-5f));
        Assert.That(Vector3.Dot(aim.transform.right, Vector3.up), Is.EqualTo(0).Within(1e-5f), "up in the plane of the scene's up");
        Assert.That((look.transform.forward - (leg.position - look.transform.position).normalized).magnitude, Is.LessThan(1e-5f));
        Assert.That(Vector3.Dot(look.transform.right, (upObject.position - look.transform.position).normalized), Is.EqualTo(0).Within(1e-5f), "up towards the up object");
        Assert.That((rolled.transform.forward - (source.position - rolled.transform.position).normalized).magnitude, Is.LessThan(1e-5f));
        Assert.That(Quaternion.Angle(rolled.transform.rotation, Quaternion.LookRotation(source.position - rolled.transform.position)), Is.EqualTo(30).Within(1e-2f), "the roll");
        Assert.That(ConstraintEvaluation.Run(root), Is.Empty, "settled");
    }

    // VRChat's constraints too, one added since the last frame included (VRChat registers it on a frame of its own).
    [Test] public void EachVRChatConstraintKindEndsWhereTheEngineHoldsIt()
    {
        var root = Own(new GameObject("Avatar")).transform;
        var source = Child(root, "Source", new Vector3(1, 2, 3));
        source.rotation = Quaternion.Euler(30, 40, 50); source.localScale = new Vector3(2, 3, 4);
        T Add<T>(string name, Vector3 at, Transform to) where T : VRC.Dynamics.VRCConstraintBase
        {
            var c = Child(root, name, at).gameObject.AddComponent<T>();
            c.Sources.Add(new VRC.Dynamics.VRCConstraintSource(to, 1f)); c.Locked = true; c.IsActive = true;
            return c;
        }
        var place = Add<VRC.SDK3.Dynamics.Constraint.Components.VRCPositionConstraint>("Place", Vector3.zero, source);
        var turn = Add<VRC.SDK3.Dynamics.Constraint.Components.VRCRotationConstraint>("Turn", Vector3.zero, source);
        var size = Add<VRC.SDK3.Dynamics.Constraint.Components.VRCScaleConstraint>("Size", Vector3.zero, source);
        var parent = Add<VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint>("Parent", Vector3.zero, source);
        var aim = Add<VRC.SDK3.Dynamics.Constraint.Components.VRCAimConstraint>("Aim", new Vector3(0, 0, -1), source);
        var look = Add<VRC.SDK3.Dynamics.Constraint.Components.VRCLookAtConstraint>("Look", new Vector3(-1, 0, 0), source);

        Assert.That(ConstraintEvaluation.Settle(root).Count, Is.EqualTo(6), "every constrained object");
        Assert.That(Vector3.Distance(place.transform.position, source.position), Is.LessThan(1e-5f));
        Assert.That(Quaternion.Angle(turn.transform.rotation, source.rotation), Is.LessThan(1e-3f));
        Assert.That(Vector3.Distance(size.transform.localScale, source.localScale), Is.LessThan(1e-5f));
        Assert.That(Vector3.Distance(parent.transform.position, source.position), Is.LessThan(1e-5f));
        Assert.That(Quaternion.Angle(parent.transform.rotation, source.rotation), Is.LessThan(1e-3f));
        Assert.That((aim.transform.forward - (source.position - aim.transform.position).normalized).magnitude, Is.LessThan(1e-5f));
        Assert.That((look.transform.forward - (source.position - look.transform.position).normalized).magnitude, Is.LessThan(1e-5f));
        Assert.That(ConstraintEvaluation.Run(root), Is.Empty, "settled");
    }

    // A neck an aim constraint turns towards a target (the person's), a head under it, and a garment skinned to both: the
    // version moves the neck, so the constraint turns it differently. The garment keeps the shape it had before the install
    // once the engine has evaluated the constraint, not only until the next frame (on a metre Digi a garment ended 22 mm
    // away from where the same avatar without the install has it).
    [Test] public void ClothingUnderABoneAConstraintTurnsKeepsItsShape()
    {
        var model = Own(new GameObject("Model"));
        var mn = Child(Child(model.transform, "Armature", Vector3.zero), "Neck", Vector3.up);
        Child(mn, "Head", new Vector3(0, .2f, 0));
        var avatar = Own(new GameObject("PoseLedgerTestAvatar"));
        var owner = avatar.AddComponent<MyCustomBase>();
        var neck = Child(Child(avatar.transform, "Armature", Vector3.zero), "Neck", Vector3.up);
        var head = Child(neck, "Head", new Vector3(0, .2f, 0)); head.localRotation = Quaternion.Euler(0, 8, 0);
        var target = Child(avatar.transform, "AimTarget", new Vector3(.3f, 1.2f, 1));
        var aim = neck.gameObject.AddComponent<UnityEngine.Animations.AimConstraint>();
        aim.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = target, weight = 1 });
        aim.aimVector = Vector3.forward; aim.upVector = Vector3.up; aim.locked = true; aim.constraintActive = true;
        var cloth = new GameObject("Cloth"); cloth.transform.SetParent(avatar.transform, false);
        var renderer = cloth.AddComponent<SkinnedMeshRenderer>();
        var mesh = new Mesh { name = "ClothMesh", vertices = new[] { new Vector3(0, 1.1f, .1f), new Vector3(.1f, 1.3f, .1f), new Vector3(0, 1.4f, .2f) }, triangles = new[] { 0, 1, 2 } };
        owned.Add(mesh);
        mesh.boneWeights = new[] { new BoneWeight { boneIndex0 = 0, weight0 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 1 } };
        // Captured where the engine holds the avatar (MCB evaluates the constraints before recording it).
        ConstraintEvaluation.Settle(avatar.transform);
        renderer.bones = new[] { neck, head };
        mesh.bindposes = new[] { neck.worldToLocalMatrix * cloth.transform.localToWorldMatrix, head.worldToLocalMatrix * cloth.transform.localToWorldMatrix };
        renderer.sharedMesh = mesh;
        var baked = new Mesh(); owned.Add(baked); renderer.BakeMesh(baked);
        var before = baked.vertices.Select(cloth.transform.TransformPoint).ToArray();
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model }, owner);
        // The install: the version's skeleton (a longer neck, its head at rest).
        neck.localPosition = new Vector3(0, 1.05f, -.02f); neck.localRotation = Quaternion.identity; head.localRotation = Quaternion.identity;
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.KeepPlaces(snapshot);
        Assert.That(VersionPoseLedgerService.SettleConstraints(snapshot), Is.GreaterThan(0), "the aim turned the neck");
        Assert.That(VersionPoseLedgerService.RebindClothing(snapshot), Is.EqualTo(1));
        Assert.That(ConstraintEvaluation.Run(avatar.transform), Is.Empty, "nothing moves at the next frame");
        renderer.BakeMesh(baked);
        var after = baked.vertices.Select(cloth.transform.TransformPoint).ToArray();
        for (int i = 0; i < before.Length; i++) Assert.That(Vector3.Distance(before[i], after[i]), Is.LessThan(1e-5f), "vertex " + i);
    }

    // An armature the person scaled on its own (a bigger avatar, the bones as the model has them) is a pose: the restore
    // puts the model's scale back and the carry gives the person's size again.
    [Test] public void AnArmatureScaledOnItsOwnIsAPoseCarriedBack()
    {
        var (model, avatar, _) = Rig();
        var armature = avatar.transform.Find("Armature"); armature.localScale = Vector3.one * 1.1f;
        // Only the size changed (this small rig's other edits would outnumber its unadjusted bones).
        avatar.transform.Find("Armature/Hips").localPosition = Vector3.up; avatar.transform.Find("Armature/Hips/Tail").localRotation = Quaternion.identity;
        var head = avatar.transform.Find("Armature/Hips/Leg");
        var place = head.position;
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, model.transform);
        Assert.That(armature.localScale, Is.EqualTo(Vector3.one), "the model's");
        VersionPoseLedgerService.CarryPose(snapshot);
        Assert.That(armature.localScale.x, Is.EqualTo(1.1f).Within(1e-5f));
        Assert.That(Vector3.Distance(head.position, place), Is.LessThan(1e-5f));
    }

    // Rexouium's digitigrade legs follow Unity constraints, which the editor evaluates at moments of its own: a leg the
    // constraint moved after the install is not the person's edit, and going back gives it its value from before (a Jax
    // avatar kept a 1.7 degree leg twist after going back).
    [Test] public void ABoneAConstraintMovedWhileInstalledGoesBackExactly()
    {
        var (model, avatar, owner) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        var constraint = leg.gameObject.AddComponent<UnityEngine.Animations.ParentConstraint>();
        constraint.weight = 1f; constraint.constraintActive = true;
        var before = (leg.localPosition, leg.localRotation);
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        avatar.transform.Find("Armature/Hips").localPosition = Vector3.up;
        leg.localRotation = Quaternion.Euler(0, 20, 0);
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.Record(owner, snapshot);
        // The editor evaluates the constraint while the version is on.
        leg.localRotation = Quaternion.Euler(0, 5, 0);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        leg.localRotation = Quaternion.identity;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        Assert.That(leg.localRotation, Is.EqualTo(before.localRotation));
        Assert.That(leg.localPosition, Is.EqualTo(before.localPosition));
    }

    private static UnityEngine.Animations.PositionConstraint FollowX(Transform t, Transform source)
    {
        var c = t.gameObject.AddComponent<UnityEngine.Animations.PositionConstraint>();
        c.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = source, weight = 1 });
        c.translationAxis = UnityEngine.Animations.Axis.X; c.locked = true; c.constraintActive = true;
        return c;
    }

    // The tester's case: a constraint held the leg's X while the version was on, and the person removed it before going
    // back. The install records the value the engine settles the leg at, and which channels it drove: X was never the
    // person's edit, so it goes back to theirs from before (-1), not to the model's rest (0).
    [Test] public void AConstraintRemovedWhileInstalledStillGivesThePersonsValueBack()
    {
        var (model, avatar, owner) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        var source = Child(avatar.transform, "Source", Vector3.zero); source.position = leg.position;
        var constraint = FollowX(leg, source);
        ConstraintEvaluation.Settle(avatar.transform);
        var before = leg.localPosition;
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        leg.localPosition = new Vector3(-2, .5f, 0);
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.Record(owner, snapshot);
        Assert.That(leg.localPosition.x, Is.EqualTo(before.x).Within(1e-6f), "recorded where the engine holds it");
        Assert.That(owner.poseLedger.entries.Any(e => e.driven != 0), Is.True, "the driven channels are recorded");
        Object.DestroyImmediate(constraint);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        leg.localPosition = Vector3.zero;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        Assert.That(leg.localPosition.x, Is.EqualTo(before.x).Within(1e-6f), "the person's, not the rest's 0");
        Assert.That(leg.localPosition.y, Is.EqualTo(before.y), "the version's .5 gone");
    }

    // A constraint the person added while the version was on drives the leg once they go back: it ends where the engine
    // holds it (-1.5), not at the value from before the install.
    [Test] public void AConstraintAddedWhileInstalledEndsWhereTheEngineHoldsIt()
    {
        var (model, avatar, owner) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        leg.localPosition = Vector3.left * 2;
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.Record(owner, snapshot);
        var source = Child(avatar.transform, "Source", Vector3.zero); source.position = new Vector3(-1.5f, 0, 0);
        FollowX(leg, source);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        leg.localPosition = Vector3.zero;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        Assert.That(leg.position.x, Is.EqualTo(-1.5f).Within(1e-5f), "the engine's");
        Assert.That(ConstraintEvaluation.Run(avatar.transform), Is.Empty, "nothing moves at the next frame");
    }

    // Two objects following each other with an offset move on every evaluation and never settle. The documented outcome:
    // after MaxPasses evaluations everything they drive is put back exactly where it was, nothing is reported moved, and
    // an install and going back leave them as they were.
    [Test] public void ConstraintsInALoopAreLeftWhereTheyWere()
    {
        var (model, avatar, owner) = Rig();
        var a = Child(avatar.transform, "A", new Vector3(0, 0, 1)); var b = Child(avatar.transform, "B", new Vector3(0, 0, 2));
        void Follow(Transform t, Transform to)
        {
            var c = t.gameObject.AddComponent<UnityEngine.Animations.ParentConstraint>();
            int i = c.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = to, weight = 1 });
            c.SetTranslationOffset(i, new Vector3(0, 0, .1f)); c.locked = true; c.constraintActive = true;
        }
        Follow(a, b); Follow(b, a);
        var start = new[] { a, b }.ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
        void Unchanged(string what)
        {
            foreach (var pair in start)
            {
                Assert.That(pair.Key.localPosition, Is.EqualTo(pair.Value.localPosition), what + " " + pair.Key.name);
                Assert.That(pair.Key.localRotation, Is.EqualTo(pair.Value.localRotation), what + " " + pair.Key.name);
                Assert.That(pair.Key.localScale, Is.EqualTo(pair.Value.localScale), what + " " + pair.Key.name);
            }
        }
        Assert.That(ConstraintEvaluation.Run(avatar.transform), Is.Not.Empty, "one evaluation moves them");
        foreach (var pair in start) { pair.Key.localPosition = pair.Value.localPosition; }
        Assert.That(ConstraintEvaluation.Settle(avatar.transform, out bool settled), Is.Empty);
        Assert.That(settled, Is.False);
        Unchanged("settle");
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        Assert.That(VersionPoseLedgerService.SettleConstraints(snapshot), Is.EqualTo(0));
        Unchanged("install");
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.Record(owner, snapshot);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        VersionPoseLedgerService.FinishRestore(owner, pending);
        Unchanged("going back");
    }

    // The engine's stages evaluate every constraint loaded in the editor. An install on one avatar changes nothing of
    // another's: neither where its constrained objects are nor its constraints' settings (an unlocked one included).
    [Test] public void EvaluatingOneAvatarsConstraintsChangesNothingElsewhere()
    {
        var (_, avatar, _) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        var source = Child(avatar.transform, "Source", new Vector3(-3, 0, 0));
        FollowX(leg, source);
        var other = Own(new GameObject("Other avatar")).transform;
        var otherSource = Child(other, "Source", new Vector3(4, 5, 6));
        var locked = FollowX(Child(other, "Locked", Vector3.zero), otherSource);
        var unlocked = Child(other, "Unlocked", new Vector3(1, 0, 0)).gameObject.AddComponent<UnityEngine.Animations.ParentConstraint>();
        unlocked.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = otherSource, weight = 1 }); unlocked.constraintActive = true; unlocked.locked = false;
        var vrc = Child(other, "VRChat", Vector3.zero).gameObject.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCPositionConstraint>();
        vrc.Sources.Add(new VRC.Dynamics.VRCConstraintSource(otherSource, 1f)); vrc.Locked = true; vrc.IsActive = true;
        var outside = other.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
        var settings = other.GetComponentsInChildren<Behaviour>().ToDictionary(c => c, c => EditorJsonUtility.ToJson(c));
        Assert.That(ConstraintEvaluation.Run(avatar.transform, out int putBack), Has.Member(leg));
        Assert.That(putBack, Is.GreaterThan(0), "the engine moved the other avatar's objects, and they were put back");
        Assert.That(leg.position.x, Is.EqualTo(-3f).Within(1e-5f), "the avatar's own constraint evaluated");
        foreach (var pair in outside)
        {
            Assert.That(pair.Key.localPosition, Is.EqualTo(pair.Value.localPosition), pair.Key.name);
            Assert.That(pair.Key.localRotation, Is.EqualTo(pair.Value.localRotation), pair.Key.name);
            Assert.That(pair.Key.localScale, Is.EqualTo(pair.Value.localScale), pair.Key.name);
        }
        foreach (var pair in settings) Assert.That(EditorJsonUtility.ToJson(pair.Key), Is.EqualTo(pair.Value), pair.Key.name);
    }

    // The tester's case: a switched-off VRChat constraint outside the avatar named one of its bones as its target, and the
    // bone was put back after every evaluation, cancelling the avatar's own constraint on it. A constraint that is off
    // moves nothing, and nothing inside the avatar is ever put back.
    [Test] public void AConstraintSwitchedOffOutsideTheAvatarDoesNotHoldItsBones()
    {
        var (_, avatar, _) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        var source = Child(avatar.transform, "Source", new Vector3(1, 0, 0));
        FollowX(leg, source);
        var off = Own(new GameObject("Outside")).AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCPositionConstraint>();
        off.TargetTransform = leg; off.IsActive = false; off.enabled = false;
        Assert.That(ConstraintEvaluation.Run(avatar.transform, out int putBack), Has.Member(leg));
        Assert.That(leg.position.x, Is.EqualTo(1f).Within(1e-5f), "the avatar's own constraint");
        Assert.That(putBack, Is.EqualTo(0));
        // Switched on but on a hidden object: it moves nothing either.
        off.enabled = true; off.IsActive = true; off.gameObject.SetActive(false);
        source.position = new Vector3(2, 0, 0);
        ConstraintEvaluation.Run(avatar.transform);
        Assert.That(leg.position.x, Is.EqualTo(2f).Within(1e-5f));
    }

    // Objects outside the avatar the engine moved or turned are put back bit for bit (Unity's rotation setter, and the
    // engine's evaluation, change the last bit of these rotations), and one nothing moved is not written at all.
    [Test] public void ObjectsOutsideTheAvatarKeepTheirRotationsBitForBit()
    {
        var (_, avatar, _) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        FollowX(leg, Child(avatar.transform, "Source", new Vector3(1, 0, 0)));
        var other = Own(new GameObject("Other avatar")).transform;
        var otherSource = Child(other, "Source", new Vector3(4, 5, 6));
        otherSource.localRotation = Quaternion.Euler(31, -77, 12);
        var moved = Child(other, "Moved", Vector3.zero);
        var still = Child(other, "Still", Vector3.zero);
        var turned = Child(other, "Turned", Vector3.zero);
        // Rotations whose bits the setter changes when they are written again (the tester's).
        moved.localRotation = Quaternion.Euler(14 * 3.13f, 14 * 4.17f, 14 * -7.35f);
        still.localRotation = Quaternion.Euler(15 * 3.13f, 15 * 4.17f, 15 * -7.35f);
        turned.localRotation = Quaternion.Euler(15 * 3.13f, 15 * 4.17f, 15 * -7.35f);
        FollowX(moved, otherSource);
        var turn = turned.gameObject.AddComponent<UnityEngine.Animations.RotationConstraint>();
        turn.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = otherSource, weight = 1 }); turn.locked = true; turn.constraintActive = true;
        var before = new[] { moved, still, turned }.ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
        int stillDirty = EditorUtility.GetDirtyCount(still);
        Assert.That(ConstraintEvaluation.Run(avatar.transform, out int putBack), Has.Member(leg));
        Assert.That(putBack, Is.EqualTo(2), "the moved and the turned objects");
        foreach (var pair in before)
        {
            Assert.That(pair.Key.localPosition, Is.EqualTo(pair.Value.localPosition), pair.Key.name);
            Assert.That(pair.Key.localScale, Is.EqualTo(pair.Value.localScale), pair.Key.name);
        }
        foreach (var pair in before)
            for (int i = 0; i < 4; i++)
                Assert.That(System.BitConverter.SingleToInt32Bits(pair.Key.localRotation[i]), Is.EqualTo(System.BitConverter.SingleToInt32Bits(pair.Value.localRotation[i])), pair.Key.name + " " + i);
        Assert.That(EditorUtility.GetDirtyCount(still), Is.EqualTo(stillDirty), "nothing moved it: not written");
    }

    // The tester's case: a constrained child of a prefab instance outside the avatar, its pose not an override of the
    // prefab. Putting it back after the evaluation recorded position and rotation overrides on the instance: they are put
    // back as they were too, with its values bit for bit.
    [Test] public void ObjectsOfAPrefabOutsideTheAvatarGetNoOverrides()
    {
        const string path = "Assets/__McbPoseLedgerPrefab.prefab";
        var (_, avatar, _) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        FollowX(leg, Child(avatar.transform, "Source", new Vector3(1, 0, 0)));
        var template = new GameObject("Prop");
        var child = new GameObject("Turned").transform; child.SetParent(template.transform, false);
        child.localPosition = new Vector3(0.27f, 0.3f, -0.1f); child.localRotation = Quaternion.Euler(23.4321f, 47.76f, -11.03f);
        var parent = child.gameObject.AddComponent<UnityEngine.Animations.ParentConstraint>();
        parent.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = template.transform, weight = 1 });
        parent.locked = true; parent.constraintActive = true;
        var asset = PrefabUtility.SaveAsPrefabAsset(template, path);
        Object.DestroyImmediate(template);
        try
        {
            var instance = Own((GameObject)PrefabUtility.InstantiatePrefab(asset));
            instance.transform.position = Vector3.one;
            var turned = instance.transform.Find("Turned");
            string Overrides() => string.Join("|", PrefabUtility.GetPropertyModifications(instance).Select(m => m.target.name + ":" + m.propertyPath + "=" + m.value));
            string before = Overrides();
            var pose = (turned.localPosition, turned.localRotation, turned.localScale);
            Assert.That(before, Does.Not.Contain("Turned:"), "the child's pose is the prefab's");
            Assert.That(ConstraintEvaluation.Run(avatar.transform, out int putBack), Has.Member(leg));
            Assert.That(putBack, Is.GreaterThan(0), "the engine moved the child, so it was put back");
            Assert.That(Overrides(), Is.EqualTo(before));
            Assert.That(turned.localPosition, Is.EqualTo(pose.localPosition));
            for (int i = 0; i < 4; i++)
                Assert.That(System.BitConverter.SingleToInt32Bits(turned.localRotation[i]), Is.EqualTo(System.BitConverter.SingleToInt32Bits(pose.localRotation[i])));
        }
        finally { AssetDatabase.DeleteAsset(path); }
    }

    // The tester's cases: while the version was on, the leg's constraint got half its weight, another source, or its
    // source moved. Going back gave the leg its value from before (-1); the engine holds it elsewhere (-2, -3, -4), where
    // an avatar that never had the version is. Going back ends where the engine holds it, whatever changed.
    [TestCase("weight", -2f)]
    [TestCase("source", -3f)]
    [TestCase("moved", -4f)]
    public void AConstraintChangedWhileInstalledEndsWhereTheEngineHoldsIt(string change, float expected)
    {
        var source = Own(new GameObject("Source")).transform; source.position = Vector3.left;
        var second = Own(new GameObject("Second")).transform; second.position = Vector3.left * 3;
        UnityEngine.Animations.PositionConstraint constraint = null;
        var leg = ConstrainedLeg(go => constraint = FollowX(go.transform, source), _ =>
        {
            if (change == "weight") { source.position = Vector3.left * 3; constraint.weight = .5f; }
            if (change == "source") constraint.SetSource(0, new UnityEngine.Animations.ConstraintSource { sourceTransform = second, weight = 1 });
            if (change == "moved") source.position = Vector3.left * 4;
        });
        Assert.That(leg.position.x, Is.EqualTo(expected).Within(1e-5f), "the engine's");
        Assert.That(ConstraintEvaluation.Run(leg.root), Is.Empty, "nothing moves at the next frame");
    }

    // Only what an active constraint drives is excused. The leg: the version moved it (left to left * 2) and a constraint
    // sits on it; while the version is on, the constraint writes its channels and the person edits others. Going back:
    // the driven channels get the person's values from before, the person's edits on the others stay.
    private Transform ConstrainedLeg(System.Action<GameObject> constrain, System.Action<Transform> installed)
    {
        var (model, avatar, owner) = Rig();
        var leg = avatar.transform.Find("Armature/Hips/Leg");
        constrain(leg.gameObject);
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        leg.localPosition = Vector3.left * 2;
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.Record(owner, snapshot);
        installed(leg);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        leg.localPosition = Vector3.left; leg.localRotation = Quaternion.identity; leg.localScale = Vector3.one;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        return leg;
    }

    private static T On<T>(GameObject go) where T : Behaviour, UnityEngine.Animations.IConstraint
    {
        var c = go.AddComponent<T>(); c.weight = 1f; c.constraintActive = true; return c;
    }

    private static void IsRotation(Transform t, Quaternion expected, string what) =>
        Assert.That(Quaternion.Angle(t.localRotation, expected), Is.LessThan(0.01f), what);

    // The tester's case: a rotation constraint excused the person's scale edit too (1.25 went back to 1.00).
    [Test] public void ARotationConstraintExcusesOnlyRotation()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.RotationConstraint>(go),
            t => { t.localRotation = Quaternion.Euler(0, 5, 0); t.localScale = Vector3.one * 1.25f; t.localPosition += new Vector3(0, 0, .2f); });
        Assert.That(leg.localScale, Is.EqualTo(Vector3.one * 1.25f), "the person's scale");
        Assert.That(leg.localPosition, Is.EqualTo(Vector3.left + new Vector3(0, 0, .2f)), "the person's move");
        Assert.That(leg.localRotation, Is.EqualTo(Quaternion.identity), "the driven rotation");
    }

    [Test] public void ARotationConstraintOnOneAxisExcusesOnlyThatAngle()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.RotationConstraint>(go).rotationAxis = UnityEngine.Animations.Axis.Y,
            t => t.localRotation = Quaternion.Euler(7, 5, 0));
        IsRotation(leg, Quaternion.Euler(7, 0, 0), "the person's 7 degrees about X stay, the driven 5 about Y do not");
        var still = ConstrainedLeg(go => On<UnityEngine.Animations.RotationConstraint>(go).rotationAxis = UnityEngine.Animations.Axis.Y,
            t => t.localRotation = Quaternion.Euler(0, 5, 0));
        Assert.That(still.localRotation, Is.EqualTo(Quaternion.identity), "only the driven angle changed: exactly as before");
    }

    [Test] public void APositionConstraintExcusesOnlyItsAxes()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.PositionConstraint>(go).translationAxis = UnityEngine.Animations.Axis.X,
            t => t.localPosition = new Vector3(-1.5f, 0, .2f));
        Assert.That(leg.localPosition, Is.EqualTo(new Vector3(-1, 0, .2f)), "x driven, the person's z kept");
        var all = ConstrainedLeg(go => On<UnityEngine.Animations.PositionConstraint>(go),
            t => { t.localPosition = new Vector3(-1.5f, 3, .2f); t.localRotation = Quaternion.Euler(0, 0, 9); });
        Assert.That(all.localPosition, Is.EqualTo(Vector3.left), "every axis driven");
        IsRotation(all, Quaternion.Euler(0, 0, 9), "the person's turn");
    }

    [Test] public void AScaleConstraintExcusesOnlyItsAxes()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.ScaleConstraint>(go).scalingAxis = UnityEngine.Animations.Axis.Y,
            t => t.localScale = new Vector3(1.25f, 2, 1));
        Assert.That(leg.localScale, Is.EqualTo(new Vector3(1.25f, 1, 1)), "y driven, the person's x kept");
        Assert.That(leg.localPosition, Is.EqualTo(Vector3.left));
    }

    [Test] public void AParentConstraintExcusesItsPositionAndRotationAxesNotScale()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.ParentConstraint>(go),
            t => { t.localPosition = new Vector3(-3, 1, 0); t.localRotation = Quaternion.Euler(20, 0, 0); t.localScale = Vector3.one * 1.25f; });
        Assert.That(leg.localPosition, Is.EqualTo(Vector3.left));
        Assert.That(leg.localRotation, Is.EqualTo(Quaternion.identity));
        Assert.That(leg.localScale, Is.EqualTo(Vector3.one * 1.25f), "the person's scale");
        var frozen = ConstrainedLeg(go =>
            {
                var c = On<UnityEngine.Animations.ParentConstraint>(go);
                c.translationAxis = UnityEngine.Animations.Axis.Z; c.rotationAxis = UnityEngine.Animations.Axis.None;
            },
            t => { t.localPosition = new Vector3(-2, .5f, 4); t.localRotation = Quaternion.Euler(20, 0, 0); });
        Assert.That(frozen.localPosition, Is.EqualTo(new Vector3(-1, .5f, 0)), "z driven, the person's y kept");
        IsRotation(frozen, Quaternion.Euler(20, 0, 0), "no rotation axis driven");
    }

    [Test] public void AnAimConstraintExcusesItsRotationAxes()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.AimConstraint>(go).rotationAxis = UnityEngine.Animations.Axis.X | UnityEngine.Animations.Axis.Y | UnityEngine.Animations.Axis.Z,
            t => { t.localRotation = Quaternion.Euler(10, 30, 0); t.localPosition += Vector3.up; });
        Assert.That(leg.localRotation, Is.EqualTo(Quaternion.identity));
        Assert.That(leg.localPosition, Is.EqualTo(Vector3.left + Vector3.up), "the person's move");
        var yOnly = ConstrainedLeg(go => On<UnityEngine.Animations.AimConstraint>(go).rotationAxis = UnityEngine.Animations.Axis.Y,
            t => t.localRotation = Quaternion.Euler(0, 30, 6));
        IsRotation(yOnly, Quaternion.Euler(0, 0, 6), "the person's 6 degrees about Z");
    }

    [Test] public void ALookAtConstraintExcusesTheWholeRotationOnly()
    {
        var leg = ConstrainedLeg(go => On<UnityEngine.Animations.LookAtConstraint>(go),
            t => { t.localRotation = Quaternion.Euler(10, 30, 50); t.localScale = Vector3.one * 1.25f; });
        Assert.That(leg.localRotation, Is.EqualTo(Quaternion.identity));
        Assert.That(leg.localScale, Is.EqualTo(Vector3.one * 1.25f));
    }

    // Disabled, inactive or at weight 0, a constraint drives nothing: the person's turn is theirs.
    [Test] public void AConstraintThatIsOffExcusesNothing()
    {
        var turned = Quaternion.Euler(0, 5, 0);
        foreach (var off in new System.Action<UnityEngine.Animations.RotationConstraint>[]
                     { c => c.weight = 0f, c => c.constraintActive = false, c => c.enabled = false })
        {
            var leg = ConstrainedLeg(go => off(On<UnityEngine.Animations.RotationConstraint>(go)), t => t.localRotation = turned);
            IsRotation(leg, turned, "kept");
        }
    }

    // The tester's case: an enabled, active X rotation constraint on an object that is switched off (or under one) counted
    // as driving. A constraint on an inactive object never runs.
    [Test] public void AConstraintOnAnInactiveObjectDrivesNothing()
    {
        var (_, avatar, _) = Rig();
        var root = avatar.transform;
        var dormant = new GameObject("Dormant").transform; dormant.SetParent(root, false);
        var below = new GameObject("Below").transform; below.SetParent(dormant, false);
        var unity = On<UnityEngine.Animations.RotationConstraint>(dormant.gameObject);
        unity.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = root, weight = 1 });
        unity.rotationAxis = UnityEngine.Animations.Axis.X;
        var vrc = below.gameObject.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCRotationConstraint>();
        vrc.IsActive = true; vrc.GlobalWeight = 1f;
        Assert.That(VersionPoseLedgerService.Driven(root).ContainsKey(dormant), Is.True, "active, it drives");
        Assert.That(VersionPoseLedgerService.Driven(root).ContainsKey(below), Is.True, "active, it drives");
        dormant.gameObject.SetActive(false);
        Assert.That(unity.enabled && unity.constraintActive, Is.True, "its own switches stay on");
        var driven = VersionPoseLedgerService.Driven(root);
        Assert.That(driven.ContainsKey(dormant), Is.False, "Unity's, inactive");
        Assert.That(driven.ContainsKey(below), Is.False, "VRChat's, under an inactive object");
    }

    [Test] public void AVRChatRotationConstraintExcusesOnlyTheAnglesItAffects()
    {
        var leg = ConstrainedLeg(go =>
            {
                var c = go.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCRotationConstraint>();
                c.IsActive = true; c.GlobalWeight = 1f; c.AffectsRotationX = false; c.AffectsRotationZ = false;
            },
            t => { t.localRotation = Quaternion.Euler(7, 5, 0); t.localScale = Vector3.one * 1.25f; });
        IsRotation(leg, Quaternion.Euler(7, 0, 0), "the person's 7 degrees about X");
        Assert.That(leg.localScale, Is.EqualTo(Vector3.one * 1.25f), "the person's scale");
    }

    // A VRChat constraint can sit on another object and move its target.
    [Test] public void AVRChatConstraintDrivesItsTargetNotItself()
    {
        var leg = ConstrainedLeg(go =>
            {
                var driver = new GameObject("Driver"); driver.transform.SetParent(go.transform.parent.parent, false);
                var c = driver.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCParentConstraint>();
                c.IsActive = true; c.GlobalWeight = 1f; c.TargetTransform = go.transform;
            },
            t => { t.localPosition = new Vector3(-4, 1, 0); t.localRotation = Quaternion.Euler(0, 40, 0); t.localScale = Vector3.one * 1.25f; });
        Assert.That(leg.localPosition, Is.EqualTo(Vector3.left));
        Assert.That(leg.localRotation, Is.EqualTo(Quaternion.identity));
        Assert.That(leg.localScale, Is.EqualTo(Vector3.one * 1.25f));
    }

    [Test] public void VRChatPositionScaleAndFrozenConstraints()
    {
        var position = ConstrainedLeg(go =>
            {
                var c = go.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCPositionConstraint>();
                c.IsActive = true; c.GlobalWeight = 1f; c.AffectsPositionY = false; c.AffectsPositionZ = false;
            },
            t => t.localPosition = new Vector3(-3, .5f, 0));
        Assert.That(position.localPosition, Is.EqualTo(new Vector3(-1, .5f, 0)), "x driven, the person's y kept");
        var scale = ConstrainedLeg(go =>
            {
                var c = go.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCScaleConstraint>();
                c.IsActive = true; c.GlobalWeight = 1f;
            },
            t => { t.localScale = Vector3.one * 2; t.localRotation = Quaternion.Euler(0, 0, 9); });
        Assert.That(scale.localScale, Is.EqualTo(Vector3.one));
        IsRotation(scale, Quaternion.Euler(0, 0, 9), "the person's turn");
        // Frozen to the world, a scale constraint holds the position and rotation too.
        var frozen = ConstrainedLeg(go =>
            {
                var c = go.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCScaleConstraint>();
                c.IsActive = true; c.GlobalWeight = 1f; c.FreezeToWorld = true;
            },
            t => { t.localPosition = Vector3.right; t.localRotation = Quaternion.Euler(0, 0, 9); });
        Assert.That(frozen.localPosition, Is.EqualTo(Vector3.left));
        Assert.That(frozen.localRotation, Is.EqualTo(Quaternion.identity));
        var off = ConstrainedLeg(go =>
            {
                var c = go.AddComponent<VRC.SDK3.Dynamics.Constraint.Components.VRCScaleConstraint>();
                c.IsActive = false; c.GlobalWeight = 1f;
            },
            t => t.localScale = Vector3.one * 2);
        Assert.That(off.localScale, Is.EqualTo(Vector3.one * 2), "an inactive constraint excuses nothing");
    }

    // A mode switched while the version is on (Ultirex's dog ears) moves base bones: going back gives them what the person
    // had before the install, both a bone the install already changed and one it did not; an edit made after the mode stays.
    [Test] public void BonesAModeMovedGoBackToThePersonsPose()
    {
        var (model, avatar, owner) = Rig();
        var hips = avatar.transform.Find("Armature/Hips"); var tail = hips.Find("Tail"); var leg = hips.Find("Leg");
        var before = avatar.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        hips.localPosition = Vector3.up; tail.localRotation = Quaternion.identity; leg.localPosition = Vector3.left * 2;
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.Record(owner, snapshot);
        Assert.That(owner.poseLedger.entries.Any(e => e.transform == hips), Is.False, "the install left the hips as the person had them");
        // The mode: the leg (changed by the install) and the hips (not) move and scale.
        var touched = new List<Transform> { leg, hips };
        VersionPoseLedgerService.VersionWrites(owner, avatar.transform, touched, false);
        leg.localPosition = Vector3.left * 3; leg.localScale = Vector3.one * 1.3f;
        hips.localPosition = Vector3.up * 1.2f;
        VersionPoseLedgerService.VersionWrites(owner, avatar.transform, touched, true);
        // The person turns the leg afterwards.
        leg.localRotation = Quaternion.Euler(0, 0, 7);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        leg.localPosition = Vector3.left; leg.localScale = Vector3.one; hips.localPosition = Vector3.up; tail.localRotation = Quaternion.identity;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        Assert.That(hips.localPosition, Is.EqualTo(before[hips].localPosition), "hips");
        Assert.That(leg.localPosition, Is.EqualTo(before[leg].localPosition), "leg place");
        Assert.That(leg.localScale, Is.EqualTo(before[leg].localScale), "leg scale");
        Assert.That(Quaternion.Angle(leg.localRotation, before[leg].localRotation * Quaternion.Euler(0, 0, 7)), Is.LessThan(0.01f), "the edit made after the mode");
        Assert.That(tail.localRotation, Is.EqualTo(before[tail].localRotation), "tail");
    }

    // A body on another base installs without the migration that used to record its meshes: going back puts the base
    // model's meshes on the version's renderers, and the person's own meshes (a sculpted mesh asset, a mesh that only
    // lives in the scene) must come back from the ledger.
    [Test] public void PersonalMeshesComeBackAfterGoingBack()
    {
        var baseMesh = AssetDatabase.LoadAllAssetsAtPath("Assets/Avatars/Rexouium/FBX_Rigs/Rig1.6 (HeadJntMovedUp)/RexouiumRig1.6_V265_Fthrs_ReparentChestUp.fbx").OfType<Mesh>().FirstOrDefault();
        Assume.That(baseMesh, Is.Not.Null, "Rexouium 1.6 is not in this project");
        var (model, avatar, owner) = Rig();
        string folder = "Assets/__PoseLedgerTest_" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
        AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        try
        {
            var hips = avatar.transform.Find("Armature/Hips");
            var sculpted = new Mesh { name = "Sculpted body", vertices = new[] { Vector3.zero } };
            AssetDatabase.CreateAsset(sculpted, folder + "/sculpted.asset");
            var sceneOnly = new Mesh { name = "Scene-only piece", vertices = new[] { Vector3.one } }; owned.Add(sceneOnly);
            SkinnedMeshRenderer Piece(string name, Mesh mesh)
            {
                var r = Child(avatar.transform, name, Vector3.zero).gameObject.AddComponent<SkinnedMeshRenderer>();
                r.sharedMesh = mesh; r.bones = new[] { hips }; r.rootBone = hips; return r;
            }
            var body = Piece("Body", sculpted); var piece = Piece("Piece", sceneOnly);
            var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
            // The install: the version's meshes on both.
            var version = new Mesh { name = "Version body" }; owned.Add(version);
            body.sharedMesh = version; piece.sharedMesh = version;
            VersionPoseLedgerService.Record(owner, snapshot);
            var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
            // The reset machinery: the base model's mesh on the renderers the version replaced.
            body.sharedMesh = baseMesh; piece.sharedMesh = baseMesh;
            VersionPoseLedgerService.FinishRestore(owner, pending);
            Assert.That(body.sharedMesh, Is.SameAs(sculpted));
            Assert.That(piece.sharedMesh, Is.SameAs(sceneOnly));
            Assert.That(body.bones, Is.EqualTo(new[] { hips }));
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    // "Migrate avatar" on its own, then an install: the ledger recorded the model the body was migrated onto. Going back
    // gives the release from before MCB again first, and that mesh (a model file's too) must stay.
    [Test] public void ABodyGivenItsOldReleaseAgainKeepsThatMesh()
    {
        var meshes = AssetDatabase.LoadAllAssetsAtPath("Assets/Avatars/Rexouium/FBX_Rigs/Rig1.6 (HeadJntMovedUp)/RexouiumRig1.6_V265_Fthrs_ReparentChestUp.fbx").OfType<Mesh>().Take(2).ToArray();
        Assume.That(meshes.Length, Is.EqualTo(2), "Rexouium 1.6 is not in this project");
        Mesh migratedOnto = meshes[0], oldRelease = meshes[1];
        var (model, avatar, owner) = Rig();
        var hips = avatar.transform.Find("Armature/Hips");
        SkinnedMeshRenderer Piece(string name)
        {
            var r = Child(avatar.transform, name, Vector3.zero).gameObject.AddComponent<SkinnedMeshRenderer>();
            r.sharedMesh = migratedOnto; r.bones = new[] { hips }; r.rootBone = hips; return r;
        }
        var body = Piece("Body"); var other = Piece("Piece");
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        var version = new Mesh { name = "Version body" }; owned.Add(version);
        body.sharedMesh = version; other.sharedMesh = version;
        VersionPoseLedgerService.Record(owner, snapshot);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        // Going back: the old release's mesh on the body it was restored on; the other piece left on another model mesh.
        body.sharedMesh = oldRelease; other.sharedMesh = oldRelease;
        VersionPoseLedgerService.FinishRestore(owner, pending, null, new[] { body });
        Assert.That(body.sharedMesh, Is.SameAs(oldRelease), "The release from before MCB stays on the renderer that got it back.");
        Assert.That(other.sharedMesh, Is.SameAs(migratedOnto), "A renderer nothing restored gets its recorded mesh.");
    }

    [Test] public void SnapshotRestoresWhatAFailedSwitchLeft()
    {
        var (model, avatar, owner) = Rig();
        var hips = avatar.transform.Find("Armature/Hips");
        var start = VersionPoseLedgerService.CaptureState(avatar.transform);
        var p = hips.localPosition;
        hips.localPosition = Vector3.zero; hips.SetSiblingIndex(0);
        VersionPoseLedgerService.RestoreSnapshot(start);
        Assert.That(hips.localPosition, Is.EqualTo(p));
    }

    // A version installed before the pose ledger (UltiPaw 1.0.7 under MCB 1.13) raised the hips and turned the leg; the
    // person turned the tail. Installing the next version with the same pose must not count the old version's pose as the
    // person's (it was added a second time: hips 8 cm too high, ears, jaw and tail doubled). Going back puts back the old
    // version as it was, its pose with its meshes (MCB 1.14.6 put the original pose under the old meshes: a squashed body),
    // and installing again from there gives the version's pose once more.
    [Test] public void AVersionInstalledBeforeTheLedgerIsNotThePersonsPose()
    {
        var (model, avatar, owner) = Rig();
        var hips = avatar.transform.Find("Armature/Hips"); var leg = hips.Find("Leg"); var tail = hips.Find("Tail");
        var poseBones = OldVersionPose(hips);
        var modelHips = model.transform.Find("Armature/Hips");
        // The old install, then the person's own turn of the tail.
        InstallVersion(poseBones, modelHips);
        tail.localRotation = Quaternion.Euler(10, 0, 0);
        for (int round = 0; round < 2; round++)
        {
            var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model }, owner, Undone(poseBones, modelHips));
            Assert.That(snapshot.reference, Is.Not.Empty, string.Join("; ", snapshot.referenceNotes));
            InstallVersion(poseBones, modelHips);
            VersionPoseLedgerService.CarryPose(snapshot);
            Assert.That(Vector3.Distance(hips.localPosition, Vector3.up * 1.08f), Is.LessThan(1e-5f), "the hips at the version's height, once");
            Assert.That(Quaternion.Angle(leg.localRotation, Quaternion.Euler(0, 0, 20)), Is.LessThan(0.01f), "the leg turned by the version, once");
            Assert.That(Quaternion.Angle(tail.localRotation, Quaternion.Euler(10, 0, 0)), Is.LessThan(0.01f), "the person's tail");
            VersionPoseLedgerService.Record(owner, snapshot);
            var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
            // The reset machinery: the base's bones at the model rest.
            foreach (var pair in poseBones) { var s = Source(pair.Key, modelHips); pair.Key.localPosition = s.localPosition; pair.Key.localRotation = s.localRotation; }
            VersionPoseLedgerService.FinishRestore(owner, pending);
            Assert.That(Vector3.Distance(hips.localPosition, Vector3.up * 1.08f), Is.LessThan(1e-5f), "going back: the old version's hips, with its meshes");
            Assert.That(Quaternion.Angle(leg.localRotation, Quaternion.Euler(0, 0, 20)), Is.LessThan(0.01f), "going back: the old version's leg");
            Assert.That(Quaternion.Angle(tail.localRotation, Quaternion.Euler(10, 0, 0)), Is.LessThan(0.01f), "going back: the person's tail");
        }
    }

    // MCB 1.14.6 going back from such an install left the old version's meshes and marker on the original pose. The next
    // install took the old version's pose off bones that never had it, which cancelled the new version's pose (hips 8 cm
    // low, shoulders turned 10 degrees: a squashed body). A pose that is not on the avatar is not taken off.
    [Test] public void AnOldVersionsPoseThatIsNotOnTheAvatarIsNotTakenOff()
    {
        var (model, avatar, owner) = Rig();
        var hips = avatar.transform.Find("Armature/Hips"); var leg = hips.Find("Leg"); var tail = hips.Find("Tail");
        var poseBones = OldVersionPose(hips);
        var modelHips = model.transform.Find("Armature/Hips");
        hips.localPosition = Vector3.up;
        var undone = Undone(poseBones, modelHips);
        Assert.That(undone, Is.Empty, "the old version's pose is not on the avatar");
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model }, owner, undone);
        InstallVersion(poseBones, modelHips);
        VersionPoseLedgerService.CarryPose(snapshot);
        Assert.That(Vector3.Distance(hips.localPosition, Vector3.up * 1.08f), Is.LessThan(1e-5f), "the hips at the version's height");
        Assert.That(Quaternion.Angle(leg.localRotation, Quaternion.Euler(0, 0, 20)), Is.LessThan(0.01f), "the leg turned by the version");
        Assert.That(Quaternion.Angle(tail.localRotation, Quaternion.Euler(10, 0, 0)), Is.LessThan(0.01f), "the person's tail");
    }

    // Clothing skinned to a bone an old version (installed before the ledger) posed keeps the shape it has on the avatar
    // when the next version, with the same pose, is installed: it was fitted on the old version's pose, not the original.
    [Test] public void ClothingOnAnOldVersionsPoseKeepsItsShape()
    {
        var (model, avatar, owner) = Rig();
        avatar.name = "PoseLedgerTestAvatar";
        var hips = avatar.transform.Find("Armature/Hips"); var leg = hips.Find("Leg");
        var poseBones = OldVersionPose(hips);
        var modelHips = model.transform.Find("Armature/Hips");
        InstallVersion(poseBones, modelHips);
        var cloth = new GameObject("Cloth"); cloth.transform.SetParent(avatar.transform, false);
        var renderer = cloth.AddComponent<SkinnedMeshRenderer>();
        var mesh = new Mesh { name = "ClothMesh", vertices = new[] { Vector3.zero, Vector3.right * .1f, Vector3.up * .1f }, triangles = new[] { 0, 1, 2 } };
        owned.Add(mesh);
        mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
        renderer.bones = new[] { leg };
        mesh.bindposes = new[] { leg.worldToLocalMatrix * cloth.transform.localToWorldMatrix };
        renderer.sharedMesh = mesh;
        var baked = new Mesh(); owned.Add(baked); renderer.BakeMesh(baked);
        var before = baked.vertices.Select(cloth.transform.TransformPoint).ToArray();
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model }, owner, Undone(poseBones, modelHips));
        InstallVersion(poseBones, modelHips);
        VersionPoseLedgerService.CarryPose(snapshot);
        VersionPoseLedgerService.KeepPlaces(snapshot);
        VersionPoseLedgerService.RebindClothing(snapshot);
        renderer.BakeMesh(baked);
        var after = baked.vertices.Select(cloth.transform.TransformPoint).ToArray();
        for (int i = 0; i < before.Length; i++) Assert.That(Vector3.Distance(before[i], after[i]), Is.LessThan(1e-5f), "vertex " + i);
    }

    // The old version's authoring pose: hips 8 cm up, the leg turned; the tail is listed without a change.
    private static Dictionary<Transform, NativeMeshPayloadAuthoringPoseBone> OldVersionPose(Transform hips) => new Dictionary<Transform, NativeMeshPayloadAuthoringPoseBone>
    {
        [hips] = new NativeMeshPayloadAuthoringPoseBone { path = "Armature/Hips", localPositionOffset = new Vector3(0, .08f, 0) },
        [hips.Find("Leg")] = new NativeMeshPayloadAuthoringPoseBone { path = "Armature/Hips/Leg", localRotationDelta = Quaternion.Euler(0, 0, 20) },
        [hips.Find("Tail")] = new NativeMeshPayloadAuthoringPoseBone { path = "Armature/Hips/Tail" }
    };

    private static Transform Source(Transform t, Transform modelHips) => t.name == "Hips" ? modelHips : modelHips.Find(t.name);

    // What the payload writes: source rest plus its deltas.
    private static void InstallVersion(Dictionary<Transform, NativeMeshPayloadAuthoringPoseBone> poseBones, Transform modelHips)
    {
        foreach (var pair in poseBones)
        {
            var s = Source(pair.Key, modelHips);
            pair.Key.localPosition = s.localPosition + pair.Value.localPositionOffset;
            pair.Key.localRotation = s.localRotation * pair.Value.localRotationDelta;
        }
    }

    private static Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> Undone(
        Dictionary<Transform, NativeMeshPayloadAuthoringPoseBone> poseBones, Transform modelHips) =>
        NativeMeshPayloadService.AuthoringPoseUndone(poseBones.Select(p => (p.Key, Source(p.Key, modelHips), p.Value)).ToList());

    // Root-space pose of a transform relative to the avatar root.
    private static Matrix4x4 Space(Transform root, Transform t) => root.worldToLocalMatrix * t.localToWorldMatrix;

    private static void AssertSame(Matrix4x4 a, Matrix4x4 b, float tolerance, string what)
    {
        for (int i = 0; i < 16; i++) Assert.That(Mathf.Abs(a[i] - b[i]), Is.LessThan(tolerance), what + " [" + i + "]");
    }

    // Model and avatar: Armature/Hips/{ArmL, ArmR, LegL, LegR, Tail}, each with an end bone.
    private (GameObject model, GameObject avatar) Limbs()
    {
        var model = Own(new GameObject("Model"));
        var mh = Child(Child(model.transform, "Armature", Vector3.zero), "Hips", Vector3.up);
        foreach (var (n, p) in new[] { ("ArmL", new Vector3(-.2f, .5f, 0)), ("ArmR", new Vector3(.2f, .5f, 0)), ("LegL", new Vector3(-.1f, 0, 0)), ("LegR", new Vector3(.1f, 0, 0)), ("Tail", Vector3.back * .1f) })
            Child(Child(mh, n, p), n + "End", Vector3.down * .3f);
        var avatar = Own(Object.Instantiate(model)); avatar.name = "PoseLedgerTestAvatar"; avatar.AddComponent<MyCustomBase>();
        return (model, avatar);
    }

    [Test] public void AModelThatDoesNotReproduceTheSkeletonCarriesNothing()
    {
        var (model, avatar) = Limbs();
        // The model file's rest has an arm down, the legs splayed and the tail turned: not where the avatar's pose comes from.
        var mh = model.transform.Find("Armature/Hips");
        mh.Find("ArmR").localRotation = Quaternion.Euler(0, 0, -80);
        mh.Find("LegL").localRotation = Quaternion.Euler(0, 0, 25); mh.Find("LegR").localRotation = Quaternion.Euler(0, 0, -25);
        mh.Find("Tail").localRotation = Quaternion.Euler(30, 0, 0); mh.Find("ArmL").localRotation = Quaternion.Euler(0, 0, 5);
        mh.localPosition = Vector3.up * 1.1f;
        foreach (var end in mh.GetComponentsInChildren<Transform>().Where(t => t.name.EndsWith("End"))) end.localPosition = Vector3.down * .35f;
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        Assert.That(snapshot.reference, Is.Empty, string.Join("; ", snapshot.referenceNotes));
        // The version: its own rest pose.
        var hips = avatar.transform.Find("Armature/Hips"); hips.localPosition = Vector3.up * 1.04f;
        var before = avatar.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
        Assert.That(VersionPoseLedgerService.CarryPose(snapshot), Is.Zero);
        foreach (var pair in before) Assert.That((pair.Key.localPosition, pair.Key.localRotation, pair.Key.localScale), Is.EqualTo(pair.Value), pair.Key.name);
    }

    [Test] public void SmallAdjustmentsAreKeptInRootSpace()
    {
        var (model, avatar) = Limbs();
        var hips = avatar.transform.Find("Armature/Hips"); var leg = hips.Find("LegL");
        // 0.01 degrees: Quaternion.Angle calls it zero.
        leg.localRotation = Quaternion.Euler(0.01f, 0, 0);
        Assert.That(Quaternion.Angle(leg.localRotation, Quaternion.identity), Is.Zero);
        var person = Space(avatar.transform, leg);
        var rest = Space(model.transform, model.transform.Find("Armature/Hips/LegL"));
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        // The version lengthens the leg and turns its frame (another bone roll).
        leg.localRotation = Quaternion.Euler(0, 90, 0); leg.localPosition = new Vector3(-.12f, -.05f, 0);
        var installed = Space(avatar.transform, leg);
        VersionPoseLedgerService.CarryPose(snapshot);
        AssertSame(Space(avatar.transform, leg), person * rest.inverse * installed, 1e-6f, "the person's adjustment on the version's leg");
        var turn = Quaternion.Inverse(Quaternion.Euler(0, 90, 0)) * leg.localRotation;
        Assert.That(Mathf.Max(Mathf.Abs(turn.x), Mathf.Abs(turn.y), Mathf.Abs(turn.z)), Is.GreaterThan(5e-5f), "the 0.01 degree turn is there");
    }

    [Test] public void AnUnposedAvatarIsLeftAtTheVersionsPoseWhateverItsBoneRoll()
    {
        var (model, avatar) = Limbs();
        var hips = avatar.transform.Find("Armature/Hips"); var arm = hips.Find("ArmR");
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        // The version: a different frame for the arm (rolled 90 degrees about itself) and another hip height.
        arm.localRotation = Quaternion.Euler(0, 90, 0); hips.localPosition = Vector3.up * 1.05f;
        var before = avatar.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
        Assert.That(VersionPoseLedgerService.CarryPose(snapshot), Is.Zero, "no adjustment, nothing written");
        foreach (var pair in before) Assert.That((pair.Key.localPosition, pair.Key.localRotation, pair.Key.localScale), Is.EqualTo(pair.Value), pair.Key.name);
    }

    [Test] public void ObjectsOnABoneTheVersionMovesKeepTheirPlaceAndGoingBackKeepsWhereThePersonPutThem()
    {
        var (model, avatar) = Limbs();
        var owner = avatar.GetComponent<MyCustomBase>();
        var hips = avatar.transform.Find("Armature/Hips"); var tail = hips.Find("Tail");
        var prop = new GameObject("Prop").transform; prop.SetParent(tail, false); prop.localPosition = new Vector3(0, .1f, .05f); prop.localRotation = Quaternion.Euler(10, 20, 30);
        var place = Space(avatar.transform, prop);
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        // The version moves the tail's pivot and turns it.
        tail.localPosition += new Vector3(0, .04f, 0); tail.localRotation = Quaternion.Euler(0, 0, 15);
        VersionPoseLedgerService.CarryPose(snapshot);
        Assert.That(VersionPoseLedgerService.KeepPlaces(snapshot), Is.EqualTo(1));
        AssertSame(Space(avatar.transform, prop), place, 1e-6f, "the prop stays on the body");
        VersionPoseLedgerService.Record(owner, snapshot);
        // The person moves the prop 2 cm while the version is on.
        prop.position += new Vector3(.02f, 0, 0);
        var moved = Space(avatar.transform, prop);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        tail.localPosition -= new Vector3(0, .04f, 0); tail.localRotation = Quaternion.identity;
        VersionPoseLedgerService.FinishRestore(owner, pending);
        AssertSame(Space(avatar.transform, prop), moved, 1e-6f, "where the person put it");
        Assert.That(tail.localRotation, Is.EqualTo(Quaternion.identity));
    }

    [Test] public void ClothingOnAMovedBoneKeepsItsShapeWithOneReusedCopy()
    {
        var (model, avatar) = Limbs();
        var hips = avatar.transform.Find("Armature/Hips"); var tail = hips.Find("Tail");
        var cloth = new GameObject("Cloth"); cloth.transform.SetParent(avatar.transform, false);
        var renderer = cloth.AddComponent<SkinnedMeshRenderer>();
        var mesh = new Mesh { name = "ClothMesh", vertices = new[] { Vector3.zero, Vector3.right * .1f, Vector3.up * .1f }, triangles = new[] { 0, 1, 2 } };
        owned.Add(mesh);
        mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
        renderer.bones = new[] { tail };
        mesh.bindposes = new[] { tail.worldToLocalMatrix * cloth.transform.localToWorldMatrix };
        renderer.sharedMesh = mesh;
        var baked = new Mesh(); owned.Add(baked); renderer.BakeMesh(baked);
        var before = baked.vertices.Select(cloth.transform.TransformPoint).ToArray();
        for (int round = 0; round < 2; round++)
        {
            var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
            tail.localPosition += new Vector3(0, .05f, 0); tail.localRotation = Quaternion.Euler(0, 0, 20);
            VersionPoseLedgerService.CarryPose(snapshot);
            VersionPoseLedgerService.KeepPlaces(snapshot);
            Assert.That(VersionPoseLedgerService.RebindClothing(snapshot), Is.EqualTo(1));
            renderer.BakeMesh(baked);
            var after = baked.vertices.Select(cloth.transform.TransformPoint).ToArray();
            for (int i = 0; i < before.Length; i++) Assert.That(Vector3.Distance(before[i], after[i]), Is.LessThan(1e-5f), "vertex " + i);
            Assert.That(AssetDatabase.GetAssetPath(renderer.sharedMesh), Does.StartWith(VersionPoseLedgerService.ReboundFolder + "/PoseLedgerTestAvatar/"));
            // Going back: the original mesh and pose.
            renderer.sharedMesh = mesh; tail.localPosition -= new Vector3(0, .05f, 0); tail.localRotation = Quaternion.identity;
        }
        Assert.That(System.IO.Directory.GetFiles(VersionPoseLedgerService.ReboundFolder + "/PoseLedgerTestAvatar", "*.asset").Length, Is.EqualTo(1), "one copy, reused");
    }

    [Test] public void AnAnimatorWithoutAvatarGetsNoneBack()
    {
        var (model, avatar) = Limbs();
        var owner = avatar.GetComponent<MyCustomBase>();
        var animator = avatar.AddComponent<Animator>();
        var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
        var generic = AvatarBuilder.BuildGenericAvatar(avatar, ""); owned.Add(generic);
        animator.avatar = generic;
        VersionPoseLedgerService.Record(owner, snapshot);
        var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
        VersionPoseLedgerService.FinishRestore(owner, pending);
        Assert.That(animator.avatar, Is.Null);
    }
}
