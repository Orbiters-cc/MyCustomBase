using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;

public class CustomBaseStatsTests
{
    private readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();

    [TearDown]
    public void TearDown()
    {
        for (int i = created.Count - 1; i >= 0; i--)
        {
            if (created[i] != null) UnityEngine.Object.DestroyImmediate(created[i]);
        }
        created.Clear();
    }

    private Mesh MakeMesh(string name, int quadCount, int subMeshCount, int blendShapeCount, bool withNormalDeltas)
    {
        int vertCount = quadCount * 4;
        var vertices = new Vector3[vertCount];
        var normals = new Vector3[vertCount];
        var tangents = new Vector4[vertCount];
        var uvs = new Vector2[vertCount];
        for (int i = 0; i < vertCount; i++)
        {
            vertices[i] = new Vector3(i * 0.01f, (i % 4) * 0.1f, 0f);
            normals[i] = Vector3.up;
            tangents[i] = new Vector4(1f, 0f, 0f, 1f);
            uvs[i] = new Vector2(0.5f, 0.5f);
        }

        var mesh = new Mesh { name = name };
        mesh.vertices = vertices;
        mesh.normals = normals;
        mesh.tangents = tangents;
        mesh.uv = uvs;

        int subs = Math.Max(1, Math.Min(subMeshCount, quadCount));
        mesh.subMeshCount = subs;
        int quadsPerSub = quadCount / subs;
        for (int s = 0; s < subs; s++)
        {
            int startQuad = s * quadsPerSub;
            int endQuad = (s == subs - 1) ? quadCount : (s + 1) * quadsPerSub;
            var tris = new int[(endQuad - startQuad) * 6];
            int idx = 0;
            for (int q = startQuad; q < endQuad; q++)
            {
                int b = q * 4;
                tris[idx++] = b;
                tris[idx++] = b + 1;
                tris[idx++] = b + 2;
                tris[idx++] = b;
                tris[idx++] = b + 2;
                tris[idx++] = b + 3;
            }
            mesh.SetTriangles(tris, s);
        }

        var dv = new Vector3[vertCount];
        var dn = new Vector3[vertCount];
        var dt = new Vector3[vertCount];
        for (int shape = 0; shape < blendShapeCount; shape++)
        {
            Array.Clear(dv, 0, vertCount);
            Array.Clear(dn, 0, vertCount);
            Array.Clear(dt, 0, vertCount);
            // Move first half of vertices in position.
            for (int v = 0; v < vertCount / 2; v++)
            {
                dv[v] = new Vector3(0.01f, 0.02f, 0f);
            }
            if (withNormalDeltas)
            {
                // Non-zero normal/tangent deltas on all vertices (as FBX BlendShapeNormals=Calculate produces).
                for (int v = 0; v < vertCount; v++)
                {
                    dn[v] = new Vector3(0f, 0.1f, 0f);
                    dt[v] = new Vector3(0.1f, 0f, 0f);
                }
            }
            string shapeName = shape == 0 ? "Muscle_Chest" : "Shape_" + shape;
            mesh.AddBlendShapeFrame(shapeName, 100f, dv, withNormalDeltas ? dn : null, withNormalDeltas ? dt : null);
        }

        created.Add(mesh);
        return mesh;
    }

    private GameObject MakeModelRoot(string name, params (string childName, Mesh mesh, Material[] materials)[] parts)
    {
        var root = new GameObject(name);
        created.Add(root);
        foreach (var part in parts)
        {
            var child = new GameObject(part.childName);
            child.transform.SetParent(root.transform, false);
            var smr = child.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = part.mesh;
            if (part.materials != null) smr.sharedMaterials = part.materials;
        }
        return root;
    }

    [Test]
    public void MissingMappedRendererNeverMeasuresTheRestOfTheModel()
    {
        var mesh = MakeMesh("Shirt", 3, 1, 0, false);
        var model = MakeModelRoot("Model", ("Shirt", mesh, null));
        var bindings = new[] { new ModelFileSmrPathData { fbxMeshPath = "Body", meshName = "Body" } };
        Assert.Throws<System.IO.InvalidDataException>(() =>
            CustomBaseStatsService.MeasureModelPair(model, model, bindings, false, null, out _, out _));
    }

    [Test]
    public void IncompleteBuildOmitsTheWholeComparison()
    {
        var known = new FileManagerService.ModelFilePackageEntry {
            originalBaseStats = new CustomBaseStatValues(), customBaseStats = new CustomBaseStatValues()
        };
        Assert.IsNull(CustomBaseStatsService.ComputeForBuild(new[] { known, new FileManagerService.ModelFilePackageEntry() }, null, false, null, null));
    }

    [Test]
    public void PartialMissingBindingOrSimilarNameThrowsInsteadOfPartialComparison()
    {
        var bodyOrig = MakeMesh("Body", 6, 1, 2, false);
        var headOrig = MakeMesh("Head", 4, 1, 1, false);
        var bodyCustom = MakeMesh("Body", 8, 1, 3, false);
        var headSimilar = MakeMesh("Head_Alt", 4, 1, 1, false);

        var origRoot = MakeModelRoot("Orig", ("Body", bodyOrig, null), ("Head", headOrig, null));
        var customMissingHead = MakeModelRoot("CustomMissingHead", ("Body", bodyCustom, null));
        var customSimilarHead = MakeModelRoot("CustomSimilarHead", ("Body", bodyCustom, null), ("Head_Alt", headSimilar, null));

        var bindings = new[]
        {
            new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" },
            new ModelFileSmrPathData { avatarPath = "Head", fbxMeshPath = "Head", meshName = "Head", rendererName = "Head" },
        };

        var missingEx = Assert.Throws<System.IO.InvalidDataException>(() =>
            CustomBaseStatsService.MeasureModelPair(origRoot, customMissingHead, bindings, false, null, out _, out _));
        StringAssert.Contains("Head", missingEx.Message);

        var similarEx = Assert.Throws<System.IO.InvalidDataException>(() =>
            CustomBaseStatsService.MeasureModelPair(origRoot, customSimilarHead, bindings, false, null, out _, out _));
        StringAssert.Contains("Head", similarEx.Message);
    }

    [Test]
    public void UnreadableMeshWithBlendshapesThrowsInsteadOfReturningZeroBytes()
    {
        var mesh = MakeMesh("Body", 6, 1, 2, false);
        mesh.UploadMeshData(markNoLongerReadable: true);
        Assert.IsFalse(mesh.isReadable);
        Assert.Throws<System.IO.InvalidDataException>(() =>
            CustomBaseStatsService.MeasureMeshList(new[] { mesh }, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: false));
    }

    [Test]
    public void OptionalLogicPrefabAndVeinsTextureDoNotChangeStats()
    {
        var origValues = new CustomBaseStatValues { blendshapes = 10, polygons = 2000, materials = 2, downloadBytes = 500000, ramBytes = 2000000 };
        var customValues = new CustomBaseStatValues { blendshapes = 15, polygons = 2600, materials = 2, downloadBytes = 750000, ramBytes = 3100000 };
        var entry = new FileManagerService.ModelFilePackageEntry
        {
            originalBaseStats = origValues,
            customBaseStats = customValues
        };

        var withoutExtras = CustomBaseStatsService.ComputeForBuild(new[] { entry }, null, false, null, null);

        var logic = new GameObject("LogicPrefab");
        created.Add(logic);
        logic.AddComponent<BoxCollider>();
        var audio = logic.AddComponent<AudioSource>();
        var clip = AudioClip.Create("Fx", 44100, 1, 44100, false);
        created.Add(clip);
        audio.clip = clip;

        var veins = new Texture2D(1024, 1024, TextureFormat.RGBA32, mipChain: true);
        created.Add(veins);

        var withExtras = CustomBaseStatsService.ComputeForBuild(new[] { entry }, logic, true, veins, null);

        Assert.NotNull(withoutExtras);
        Assert.NotNull(withExtras);
        Assert.AreEqual(withoutExtras.custom.blendshapes, withExtras.custom.blendshapes);
        Assert.AreEqual(withoutExtras.custom.polygons, withExtras.custom.polygons);
        Assert.AreEqual(withoutExtras.custom.materials, withExtras.custom.materials);
        Assert.AreEqual(withoutExtras.custom.downloadBytes, withExtras.custom.downloadBytes);
        Assert.AreEqual(withoutExtras.custom.ramBytes, withExtras.custom.ramBytes);
        Assert.AreEqual(withoutExtras.delta.downloadBytes, withExtras.delta.downloadBytes);
        Assert.AreEqual(withoutExtras.delta.ramBytes, withExtras.delta.ramBytes);
    }

    [Test]
    public void ExactCountsAndSignedDeltas_PositiveAndNegative()
    {
        var origMesh = MakeMesh("Body", quadCount: 10, subMeshCount: 2, blendShapeCount: 4, withNormalDeltas: false);
        var customMesh = MakeMesh("Body", quadCount: 16, subMeshCount: 3, blendShapeCount: 7, withNormalDeltas: false);

        var origRoot = MakeModelRoot("Orig", ("Body", origMesh, null));
        var customRoot = MakeModelRoot("Custom", ("Body", customMesh, null));
        var smrPaths = new List<ModelFileSmrPathData>
        {
            new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" }
        };

        CustomBaseStatsService.MeasureModelPair(origRoot, customRoot, smrPaths, stripNonDynamicCustomNormals: true, keepDynamicNormalShape: null, out var orig, out var custom);
        var stats = CustomBaseStats.FromComparison(orig, custom);

        Assert.AreEqual(4, stats.original.blendshapes);
        Assert.AreEqual(7, stats.custom.blendshapes);
        Assert.AreEqual(3, stats.delta.blendshapes);

        Assert.AreEqual(20, stats.original.polygons);
        Assert.AreEqual(32, stats.custom.polygons);
        Assert.AreEqual(12, stats.delta.polygons);

        Assert.AreEqual(2, stats.original.materials);
        Assert.AreEqual(3, stats.custom.materials);
        Assert.AreEqual(1, stats.delta.materials);

        Assert.Greater(stats.custom.downloadBytes, stats.original.downloadBytes);
        Assert.AreEqual(stats.custom.downloadBytes - stats.original.downloadBytes, stats.delta.downloadBytes);
        Assert.Greater(stats.custom.ramBytes, stats.original.ramBytes);
        Assert.AreEqual(stats.custom.ramBytes - stats.original.ramBytes, stats.delta.ramBytes);

        // Reverse comparison verifies negative deltas.
        CustomBaseStatsService.MeasureModelPair(customRoot, origRoot, smrPaths, stripNonDynamicCustomNormals: true, keepDynamicNormalShape: null, out var heavyOrig, out var lighterCustom);
        var negStats = CustomBaseStats.FromComparison(heavyOrig, lighterCustom);
        Assert.AreEqual(-3, negStats.delta.blendshapes);
        Assert.AreEqual(-12, negStats.delta.polygons);
        Assert.AreEqual(-1, negStats.delta.materials);
        Assert.Less(negStats.delta.downloadBytes, 0L);
        Assert.Less(negStats.delta.ramBytes, 0L);
    }

    [Test]
    public void BaseOnlyIsolation_HeavyTexturesAndAccessoriesDoNotChangeStats()
    {
        var origMesh = MakeMesh("Body", quadCount: 12, subMeshCount: 2, blendShapeCount: 5, withNormalDeltas: false);
        var customMesh = MakeMesh("Body", quadCount: 20, subMeshCount: 3, blendShapeCount: 9, withNormalDeltas: false);

        // 1. Bare base models with no materials, no textures, no accessories.
        var bareOrig = MakeModelRoot("BareOrig", ("Body", origMesh, null));
        var bareCustom = MakeModelRoot("BareCustom", ("Body", customMesh, null));
        var bareSmrPaths = new List<ModelFileSmrPathData>
        {
            new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" }
        };

        CustomBaseStatsService.MeasureModelPair(bareOrig, bareCustom, bareSmrPaths, stripNonDynamicCustomNormals: true, keepDynamicNormalShape: null, out var bareOrigStats, out var bareCustomStats);
        var bare = CustomBaseStats.FromComparison(bareOrigStats, bareCustomStats);

        // 2. Heavily cluttered custom model with 4K textures on materials + high-poly clothing & accessory renderers.
        var heavyTex1 = new Texture2D(1024, 1024, TextureFormat.RGBA32, mipChain: true);
        var heavyTex2 = new Texture2D(1024, 1024, TextureFormat.RGBA32, mipChain: true);
        created.Add(heavyTex1);
        created.Add(heavyTex2);

        var shader = Shader.Find("Standard") ?? Shader.Find("Hidden/InternalErrorShader");
        var mat1 = new Material(shader) { mainTexture = heavyTex1 };
        var mat2 = new Material(shader) { mainTexture = heavyTex2 };
        var mat3 = new Material(shader) { mainTexture = heavyTex1 };
        created.Add(mat1);
        created.Add(mat2);
        created.Add(mat3);

        var accessoryMesh = MakeMesh("HeavyJacket", quadCount: 500, subMeshCount: 4, blendShapeCount: 40, withNormalDeltas: true);
        var hatMesh = MakeMesh("HeavyHat", quadCount: 250, subMeshCount: 2, blendShapeCount: 15, withNormalDeltas: true);

        var clutteredCustom = MakeModelRoot(
            "ClutteredCustom",
            ("Body", customMesh, new[] { mat1, mat2, mat3 }),
            ("HeavyJacket", accessoryMesh, new[] { mat1, mat2, mat3, mat1 }),
            ("HeavyHat", hatMesh, new[] { mat2, mat3 })
        );
        // Extra non-skinned accessory mesh & extra components on the cluttered hierarchy.
        var prop = new GameObject("ExtraProp");
        prop.transform.SetParent(clutteredCustom.transform, false);
        prop.AddComponent<MeshFilter>().sharedMesh = hatMesh;
        prop.AddComponent<MeshRenderer>().sharedMaterials = new[] { mat1, mat2 };
        prop.AddComponent<BoxCollider>();

        // Using the base's smrPaths (exact selection transferred on apply), every creator texture and accessory is excluded.
        CustomBaseStatsService.MeasureModelPair(bareOrig, clutteredCustom, bareSmrPaths, stripNonDynamicCustomNormals: true, keepDynamicNormalShape: null, out var clutteredOrigStats, out var clutteredCustomStats);
        var cluttered = CustomBaseStats.FromComparison(clutteredOrigStats, clutteredCustomStats);

        Assert.AreEqual(bare.original.blendshapes, cluttered.original.blendshapes);
        Assert.AreEqual(bare.original.polygons, cluttered.original.polygons);
        Assert.AreEqual(bare.original.materials, cluttered.original.materials);
        Assert.AreEqual(bare.original.downloadBytes, cluttered.original.downloadBytes);
        Assert.AreEqual(bare.original.ramBytes, cluttered.original.ramBytes);

        Assert.AreEqual(bare.custom.blendshapes, cluttered.custom.blendshapes);
        Assert.AreEqual(bare.custom.polygons, cluttered.custom.polygons);
        Assert.AreEqual(bare.custom.materials, cluttered.custom.materials);
        Assert.AreEqual(bare.custom.downloadBytes, cluttered.custom.downloadBytes);
        Assert.AreEqual(bare.custom.ramBytes, cluttered.custom.ramBytes);

        Assert.AreEqual(bare.delta.blendshapes, cluttered.delta.blendshapes);
        Assert.AreEqual(bare.delta.polygons, cluttered.delta.polygons);
        Assert.AreEqual(bare.delta.materials, cluttered.delta.materials);
        Assert.AreEqual(bare.delta.downloadBytes, cluttered.delta.downloadBytes);
        Assert.AreEqual(bare.delta.ramBytes, cluttered.delta.ramBytes);
    }

    [Test]
    public void AdvancedMeshStrippingReducesEstimatedDownloadAndRamWhilePreservingDynamicShapes()
    {
        var mesh = MakeMesh("Body", quadCount: 40, subMeshCount: 1, blendShapeCount: 6, withNormalDeltas: true);

        var unstripped = CustomBaseStatsService.MeasureMeshList(new[] { mesh }, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: true);
        var allStripped = CustomBaseStatsService.MeasureMeshList(new[] { mesh }, stripNonDynamicNormals: true, keepDynamicNormalShape: null, assumeReadable: true);
        var keepMuscle = CustomBaseStatsService.MeasureMeshList(
            new[] { mesh },
            stripNonDynamicNormals: true,
            keepDynamicNormalShape: name => name.IndexOf("Muscle", StringComparison.OrdinalIgnoreCase) >= 0,
            assumeReadable: true);

        // Counts stay identical regardless of normal stripping.
        Assert.AreEqual(unstripped.blendshapes, allStripped.blendshapes);
        Assert.AreEqual(unstripped.polygons, allStripped.polygons);
        Assert.AreEqual(unstripped.materials, allStripped.materials);

        // Stripping all non-dynamic normal deltas reduces both download and RAM; keeping 1 dynamic shape lands strictly in between.
        Assert.Less(allStripped.downloadBytes, keepMuscle.downloadBytes);
        Assert.Less(keepMuscle.downloadBytes, unstripped.downloadBytes);
        Assert.Less(allStripped.ramBytes, keepMuscle.ramBytes);
        Assert.Less(keepMuscle.ramBytes, unstripped.ramBytes);
    }

    [Test]
    public void CustomBaseVersionJson_OmitsNullStatsAndRoundTripsPopulatedStats()
    {
        var withoutStats = new CustomBaseVersion { version = "1.0.0", title = "Legacy", stats = null };
        string jsonWithout = JsonConvert.SerializeObject(withoutStats);
        StringAssert.DoesNotContain("\"stats\"", jsonWithout);

        var withStats = new CustomBaseVersion
        {
            version = "1.1.0",
            title = "With Stats",
            stats = CustomBaseStats.FromComparison(
                new CustomBaseStatValues { blendshapes = 212, polygons = 48200, materials = 5, downloadBytes = 6400000, ramBytes = 24800000 },
                new CustomBaseStatValues { blendshapes = 268, polygons = 61400, materials = 6, downloadBytes = 9800000, ramBytes = 39900000 })
        };
        string jsonWith = JsonConvert.SerializeObject(withStats);
        var roundTrip = JsonConvert.DeserializeObject<CustomBaseVersion>(jsonWith);

        Assert.NotNull(roundTrip.stats);
        Assert.AreEqual(CustomBaseStats.CurrentSchemaVersion, roundTrip.stats.schemaVersion);
        Assert.AreEqual(212, roundTrip.stats.original.blendshapes);
        Assert.AreEqual(268, roundTrip.stats.custom.blendshapes);
        Assert.AreEqual(56, roundTrip.stats.delta.blendshapes);
        Assert.AreEqual(13200, roundTrip.stats.delta.polygons);
        Assert.AreEqual(1, roundTrip.stats.delta.materials);
        Assert.AreEqual(3400000L, roundTrip.stats.delta.downloadBytes);
        Assert.AreEqual(15100000L, roundTrip.stats.delta.ramBytes);
    }
}
