using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// Ultirex V5 (a Rexouium 1.6 skeleton) hangs the neck and both shoulders on "ChestUp", a child of "Chest". Installed on a
// Rexouium 1.7 avatar, whose humanoid maps no upper chest, the humanoid MCB generated kept that mapping, and VRChat refused
// the build after it was made: "Spine hierarchy incorrect. Make sure that the parent of both Shoulders and the Neck is the
// Chest (or UpperChest if set)".
public class NativeHumanoidUpperChestTests
{
    private readonly List<Object> owned = new List<Object>();

    [TearDown]
    public void Clean()
    {
        foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
        owned.Clear();
    }

    [Test]
    public void AVersionWhoseNeckAndShouldersHangOnAnUpperChestGetsItMapped()
    {
        var avatar = Skeleton("Rexouium 1.7", upperChest: false);
        var version = Skeleton("Ultirex V5", upperChest: true);
        var payload = Payload(version);

        var humanoid = AvatarDefinitionGenerationService.BuildNativeMeshAvatar(payload, Mapping(avatar));
        owned.Add(humanoid);

        Assert.That(humanoid != null && humanoid.isHuman, Is.True);
        Assert.That(BoneOf(humanoid.humanDescription, HumanBodyBones.UpperChest), Is.EqualTo("ChestUp"));
        Assert.That(BoneOf(humanoid.humanDescription, HumanBodyBones.Chest), Is.EqualTo("Chest"), "The avatar's own chest stays the chest.");
        // What VRChat checks: the neck's and the shoulders' parent is the chest or the upper chest.
        var animator = version.AddComponent<Animator>();
        animator.avatar = humanoid;
        var allowed = new[] { animator.GetBoneTransform(HumanBodyBones.Chest), animator.GetBoneTransform(HumanBodyBones.UpperChest) };
        foreach (var bone in new[] { HumanBodyBones.Neck, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder })
            Assert.That(allowed, Does.Contain(animator.GetBoneTransform(bone).parent), bone + "'s parent");
    }

    [Test]
    public void AMappingThatAlreadyFitsIsLeftAsItIs()
    {
        var human = Mapping(Skeleton("Rexouium 1.7", upperChest: false)).humanDescription.human;
        // The version has no upper chest either: nothing to add.
        var flat = new Dictionary<string, string> { ["Neck"] = "Chest", ["ShoulderL"] = "Chest", ["ShoulderR"] = "Chest", ["Chest"] = "Spine" };
        Assert.That(AvatarDefinitionGenerationService.WithUpperChest(human, n => flat.TryGetValue(n, out var p) ? p : null), Is.SameAs(human));
        // Only the neck is on another bone: no single upper chest carries all three.
        var split = new Dictionary<string, string> { ["Neck"] = "ChestUp", ["ChestUp"] = "Chest", ["ShoulderL"] = "Chest", ["ShoulderR"] = "Chest", ["Chest"] = "Spine" };
        Assert.That(AvatarDefinitionGenerationService.WithUpperChest(human, n => split.TryGetValue(n, out var p) ? p : null), Is.SameAs(human));
        // An upper chest the avatar maps already is kept.
        var mapped = human.Append(new HumanBone { humanName = "UpperChest", boneName = "Other", limit = new HumanLimit { useDefaultValues = true } }).ToArray();
        var deep = new Dictionary<string, string> { ["Neck"] = "ChestUp", ["ChestUp"] = "Chest", ["ShoulderL"] = "ChestUp", ["ShoulderR"] = "ChestUp", ["Chest"] = "Spine" };
        Assert.That(AvatarDefinitionGenerationService.WithUpperChest(mapped, n => deep.TryGetValue(n, out var p) ? p : null), Is.SameAs(mapped));
    }

    private static string BoneOf(HumanDescription description, HumanBodyBones role) =>
        description.human.Where(h => h.humanName == HumanTrait.BoneName[(int)role]).Select(h => h.boneName).FirstOrDefault();

    // Rexouium-like armature: with upperChest, the neck and shoulders hang on "ChestUp" under "Chest".
    private GameObject Skeleton(string name, bool upperChest)
    {
        var root = new GameObject(name); owned.Add(root);
        var bones = new Dictionary<string, Transform>();
        void Add(string bone, string parent, Vector3 position)
        {
            var t = new GameObject(bone).transform;
            t.SetParent(parent == null ? root.transform : bones[parent], false);
            t.localPosition = position;
            bones[bone] = t;
        }
        Add("Armature", null, Vector3.zero);
        Add("Hips", "Armature", new Vector3(0, 1, 0)); Add("Spine", "Hips", new Vector3(0, .1f, 0)); Add("Chest", "Spine", new Vector3(0, .15f, 0));
        string top = "Chest";
        if (upperChest) { Add("ChestUp", "Chest", new Vector3(0, .1f, 0)); top = "ChestUp"; }
        Add("Neck", top, new Vector3(0, upperChest ? .14f : .24f, 0)); Add("Head", "Neck", new Vector3(0, .08f, 0));
        foreach (var side in new[] { "L", "R" })
        {
            float x = side == "L" ? -1 : 1;
            Add("Shoulder" + side, top, new Vector3(.05f * x, upperChest ? .05f : .15f, 0));
            Add("UpperArm" + side, "Shoulder" + side, new Vector3(.1f * x, 0, 0)); Add("LowerArm" + side, "UpperArm" + side, new Vector3(.25f * x, 0, 0));
            Add("Hand" + side, "LowerArm" + side, new Vector3(.25f * x, 0, 0));
            Add("UpperLeg" + side, "Hips", new Vector3(.1f * x, -.05f, 0)); Add("LowerLeg" + side, "UpperLeg" + side, new Vector3(0, -.45f, 0));
            Add("Foot" + side, "LowerLeg" + side, new Vector3(0, -.45f, 0));
        }
        return root;
    }

    private NativeMeshPayloadAsset Payload(GameObject version)
    {
        var payload = ScriptableObject.CreateInstance<NativeMeshPayloadAsset>();
        owned.Add(payload);
        foreach (var bone in version.GetComponentsInChildren<Transform>(true).Where(t => t != version.transform))
            payload.bones.Add(new NativeMeshPayloadBone
            {
                path = AnimationUtility.CalculateTransformPath(bone, version.transform),
                localPosition = bone.localPosition, localRotation = bone.localRotation, localScale = bone.localScale
            });
        return payload;
    }

    // The avatar's own humanoid: no upper chest (Rexouium 1.7's).
    private Avatar Mapping(GameObject root)
    {
        var map = new Dictionary<string, string>
        {
            ["Hips"] = "Hips", ["Spine"] = "Spine", ["Chest"] = "Chest", ["Neck"] = "Neck", ["Head"] = "Head",
            ["LeftShoulder"] = "ShoulderL", ["RightShoulder"] = "ShoulderR",
            ["LeftUpperArm"] = "UpperArmL", ["LeftLowerArm"] = "LowerArmL", ["LeftHand"] = "HandL",
            ["RightUpperArm"] = "UpperArmR", ["RightLowerArm"] = "LowerArmR", ["RightHand"] = "HandR",
            ["LeftUpperLeg"] = "UpperLegL", ["LeftLowerLeg"] = "LowerLegL", ["LeftFoot"] = "FootL",
            ["RightUpperLeg"] = "UpperLegR", ["RightLowerLeg"] = "LowerLegR", ["RightFoot"] = "FootR",
        };
        var description = new HumanDescription
        {
            human = map.Select(pair => new HumanBone { humanName = pair.Key, boneName = pair.Value, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
            skeleton = root.GetComponentsInChildren<Transform>(true).Select(t => new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray(),
            upperArmTwist = .5f, lowerArmTwist = .5f, upperLegTwist = .5f, lowerLegTwist = .5f, armStretch = .05f, legStretch = .05f,
        };
        var avatar = AvatarBuilder.BuildHumanAvatar(root, description);
        owned.Add(avatar);
        Assert.That(avatar.isHuman, Is.True);
        return avatar;
    }
}
