using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public class CustomBaseStatsTests
{
    private readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();
    private readonly List<string> createdAssetPaths = new List<string>();
    private readonly List<string> createdDiskDirs = new List<string>();

    [SetUp]
    public void SetUp()
    {
        // Never the project's own Library/MCB records.
        CustomBaseStatsService.MeasuringRecordFolderForTests = Path.Combine(Path.GetTempPath(), "mcb_stats_records_" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        CustomBaseStatsService.BundleBuilderForTests = null;
        CustomBaseStatsService.ProgressReporterForTests = null;
        CustomBaseStatsService.TempFolderCleanerForTests = null;
        CustomBaseStatsService.MaxMeasurableMeshBytesForTests = null;
        CustomBaseStatsService.MaxMeasurableTotalBytesForTests = null;
        if (CustomBaseStatsService.MeasuringRecordFolderForTests != null && Directory.Exists(CustomBaseStatsService.MeasuringRecordFolderForTests))
        {
            try { Directory.Delete(CustomBaseStatsService.MeasuringRecordFolderForTests, true); } catch { }
        }
        CustomBaseStatsService.MeasuringRecordFolderForTests = null;

        for (int i = created.Count - 1; i >= 0; i--)
        {
            if (created[i] != null && !EditorUtility.IsPersistent(created[i]))
            {
                UnityEngine.Object.DestroyImmediate(created[i]);
            }
        }
        created.Clear();

        for (int i = createdAssetPaths.Count - 1; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(createdAssetPaths[i]))
            {
                AssetDatabase.DeleteAsset(createdAssetPaths[i]);
            }
        }
        createdAssetPaths.Clear();

        for (int i = createdDiskDirs.Count - 1; i >= 0; i--)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(createdDiskDirs[i]) && Directory.Exists(createdDiskDirs[i]))
                {
                    Directory.Delete(createdDiskDirs[i], recursive: true);
                }
            }
            catch { }
        }
        createdDiskDirs.Clear();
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
                // Non-zero per-vertex normal/tangent deltas (as FBX BlendShapeNormals=Calculate produces on sculpted surfaces).
                for (int v = 0; v < vertCount; v++)
                {
                    float a = ((v + 1) * (shape + 3) % 97) * 0.005f;
                    float b = ((v + 7) * (shape + 5) % 89) * 0.005f;
                    dn[v] = new Vector3(a, 0.1f + b, a - b);
                    dt[v] = new Vector3(0.1f + a, b, -(a + b));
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
    public void MeasuredDownloadDifferentiatesConstantAndNoisyBlendshapeDeltas()
    {
        const int n = 6000;
        var verts = new Vector3[n];
        var tris = new int[n];
        for (int i = 0; i < n; i++)
        {
            verts[i] = new Vector3(i % 100, i / 100, 0f);
            tris[i] = i;
        }

        var constantMesh = new Mesh { name = "ConstantBody", vertices = verts, triangles = tris };
        var noisyMesh = new Mesh { name = "NoisyBody", vertices = verts, triangles = tris };
        created.Add(constantMesh);
        created.Add(noisyMesh);

        var rng = new System.Random(1881);
        var constDv = new Vector3[n];
        var noisyDv = new Vector3[n];
        for (int shape = 0; shape < 4; shape++)
        {
            for (int v = 0; v < n; v++)
            {
                constDv[v] = Vector3.up;
                noisyDv[v] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
            }
            constantMesh.AddBlendShapeFrame("Shape" + shape, 100f, constDv, null, null);
            noisyMesh.AddBlendShapeFrame("Shape" + shape, 100f, noisyDv, null, null);
        }

        var constStats = CustomBaseStatsService.MeasureMeshList(new[] { constantMesh });
        var noisyStats = CustomBaseStatsService.MeasureMeshList(new[] { noisyMesh });

        Assert.IsTrue(constStats.downloadBytes.HasValue);
        Assert.IsTrue(noisyStats.downloadBytes.HasValue);
        Assert.Greater(noisyStats.downloadBytes.Value, constStats.downloadBytes.Value * 5L,
            $"Noisy blendshapes ({noisyStats.downloadBytes} B) must compress far worse than constant blendshapes ({constStats.downloadBytes} B).");
    }

    [Test]
    public void PersistentSavedMeshAssetMatchesIndependentLzmaBundleAndLeavesNoTempFiles()
    {
        const int n = 2400;
        var verts = new Vector3[n];
        var tris = new int[n];
        for (int i = 0; i < n; i++)
        {
            verts[i] = new Vector3(i % 60, i / 60, 0f);
            tris[i] = i;
        }

        var mesh = new Mesh { name = "PersistentBody", vertices = verts, triangles = tris };
        var rng = new System.Random(42);
        var dv = new Vector3[n];
        for (int s = 0; s < 3; s++)
        {
            for (int v = 0; v < n; v++)
            {
                dv[v] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
            }
            mesh.AddBlendShapeFrame("Shape_" + s, 100f, dv, null, null);
        }

        string tempAssetDir = "Assets/MCB_StatsPersistentTest_" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetFullPath(tempAssetDir));
        createdAssetPaths.Add(tempAssetDir);
        string meshAssetPath = tempAssetDir + "/PersistentBody.asset";
        AssetDatabase.CreateAsset(mesh, meshAssetPath);
        AssetDatabase.SaveAssets();

        var persisted = AssetDatabase.LoadAssetAtPath<Mesh>(meshAssetPath);
        Assert.NotNull(persisted);
        Assert.IsTrue(AssetDatabase.Contains(persisted));

        var measured = CustomBaseStatsService.MeasureMeshList(new[] { persisted });
        Assert.IsTrue(measured.downloadBytes.HasValue);

        // Verify no temp files or meta files remain under statsBundleTemp.
        string statsTempFull = Path.GetFullPath(MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "statsBundleTemp"));
        Assert.IsFalse(Directory.Exists(statsTempFull), "Temporary statsBundleTemp directory should be cleaned up.");
        Assert.IsFalse(File.Exists(statsTempFull + ".meta"), "Temporary statsBundleTemp .meta should be cleaned up.");

        // Compare against an independent LZMA AssetBundle built directly from the saved mesh asset.
        string independentOut = Path.Combine(Path.GetTempPath(), "mcb_independent_bundle_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(independentOut);
        createdDiskDirs.Add(independentOut);
        var manifest = BuildPipeline.BuildAssetBundles(
            independentOut,
            new[] { new AssetBundleBuild { assetBundleName = "ind.ab", assetNames = new[] { meshAssetPath } } },
            BuildAssetBundleOptions.ForceRebuildAssetBundle,
            EditorUserBuildSettings.activeBuildTarget);
        Assert.NotNull(manifest);
        long independentBytes = new FileInfo(Path.Combine(independentOut, "ind.ab")).Length;

        long diff = Math.Abs(measured.downloadBytes.Value - independentBytes);
        Assert.LessOrEqual(diff, 1024L,
            $"Measured bundle ({measured.downloadBytes.Value} B) diverged from independent LZMA bundle ({independentBytes} B) by {diff} B.");
    }

    [Test]
    public void CancelledOrFailedBundleBuildOmitsDownloadWhileKeepingCountsAndRam()
    {
        var origMesh = MakeMesh("Body", quadCount: 10, subMeshCount: 2, blendShapeCount: 4, withNormalDeltas: false);
        var customMesh = MakeMesh("Body", quadCount: 16, subMeshCount: 3, blendShapeCount: 7, withNormalDeltas: false);
        var origRoot = MakeModelRoot("Orig", ("Body", origMesh, null));
        var customRoot = MakeModelRoot("Custom", ("Body", customMesh, null));
        var smrPaths = new[] { new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" } };

        // 1. User cancels progress bar -> downloadBytes omitted, counts & RAM intact.
        CustomBaseStatsService.ProgressReporterForTests = (p, msg) => true;
        CustomBaseStatsService.MeasureModelPair(origRoot, customRoot, smrPaths, false, null, out var cancelOrig, out var cancelCustom, out string cancelReason);
        var cancelStats = CustomBaseStats.FromComparison(cancelOrig, cancelCustom);

        Assert.IsFalse(cancelStats.original.downloadBytes.HasValue);
        Assert.IsFalse(cancelStats.custom.downloadBytes.HasValue);
        Assert.IsFalse(cancelStats.delta.downloadBytes.HasValue);
        Assert.AreEqual(4, cancelStats.original.blendshapes);
        Assert.AreEqual(7, cancelStats.custom.blendshapes);
        Assert.Greater(cancelStats.custom.ramBytes, cancelStats.original.ramBytes);
        StringAssert.Contains("cancelled", cancelReason);

        // 2. Unity BuildAssetBundles returns null -> downloadBytes omitted, counts & RAM intact.
        CustomBaseStatsService.ProgressReporterForTests = (p, msg) => false;
        CustomBaseStatsService.BundleBuilderForTests = (outDir, builds, opts, target) => null;
        CustomBaseStatsService.MeasureModelPair(origRoot, customRoot, smrPaths, false, null, out var failOrig, out var failCustom, out string failReason);
        var failStats = CustomBaseStats.FromComparison(failOrig, failCustom);

        Assert.IsFalse(failStats.original.downloadBytes.HasValue);
        Assert.IsFalse(failStats.custom.downloadBytes.HasValue);
        Assert.IsFalse(failStats.delta.downloadBytes.HasValue);
        Assert.AreEqual(20, failStats.original.polygons);
        Assert.AreEqual(32, failStats.custom.polygons);
        Assert.IsNotEmpty(failReason);
    }

    [Test]
    public void CancelledOrDegradedBackfillSendsNothingAndKeepsTheStoredFigures()
    {
        var origMesh = MakeMesh("Body", quadCount: 10, subMeshCount: 2, blendShapeCount: 4, withNormalDeltas: false);
        var customMesh = MakeMesh("Body", quadCount: 16, subMeshCount: 3, blendShapeCount: 7, withNormalDeltas: false);
        var origRoot = MakeModelRoot("Orig", ("Body", origMesh, null));
        var customRoot = MakeModelRoot("Custom", ("Body", customMesh, null));
        var smrPaths = new[] { new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" } };

        CustomBaseStatsService.MeasureModelPair(origRoot, customRoot, smrPaths, false, null, out var fullOrig, out var fullCustom, out _);
        var stored = CustomBaseStats.FromComparison(fullOrig, fullCustom);
        Assert.IsTrue(stored.delta.downloadBytes.HasValue);

        // The creator presses Cancel on "Measuring Base Stats": nothing is sent, whatever the page shows now.
        CustomBaseStatsService.ProgressReporterForTests = (p, msg) => true;
        CustomBaseStatsService.MeasureModelPair(origRoot, customRoot, smrPaths, false, null, out var cOrig, out var cCustom, out string cancelReason);
        var cancelled = CustomBaseStats.FromComparison(cOrig, cCustom);
        StringAssert.Contains("Nothing was sent", CustomBaseStatsService.BackfillRefusal(cancelled, cancelReason, stored));
        StringAssert.Contains("Nothing was sent", CustomBaseStatsService.BackfillRefusal(cancelled, cancelReason, null));

        // The compressed size failed on its own: complete stored figures are not replaced by poorer ones...
        string failed = "Unity did not build the measurement bundles.";
        StringAssert.Contains(failed, CustomBaseStatsService.BackfillRefusal(cancelled, failed, stored));
        // ...but a version without stats still gets the figures that could be measured.
        Assert.IsNull(CustomBaseStatsService.BackfillRefusal(cancelled, failed, null));

        // A complete measurement is sent.
        Assert.IsNull(CustomBaseStatsService.BackfillRefusal(stored, null, stored));
    }

    private GameObject MakeRiggedModelRoot(string name, params (string childName, Mesh mesh)[] parts)
    {
        var root = new GameObject(name);
        created.Add(root);
        var bone = new GameObject("Bone");
        bone.transform.SetParent(root.transform, false);
        foreach (var part in parts)
        {
            part.mesh.bindposes = new[] { Matrix4x4.identity };
            part.mesh.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1f }, part.mesh.vertexCount).ToArray();
            var child = new GameObject(part.childName);
            child.transform.SetParent(root.transform, false);
            var smr = child.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = part.mesh;
            smr.bones = new[] { bone.transform };
            smr.rootBone = bone.transform;
        }
        return root;
    }

    [Test]
    public void OriginalIsMeasuredAsShipped_LocalMeshCompressionOrReadWriteMoveNothing()
    {
        // The card compares to the default base as members install it. A creator who turned on mesh compression or
        // turned off Read/Write on their copy of the original FBX must not move its figures (or the delta).
        string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "MCB_StatsImportTest_" + Guid.NewGuid().ToString("N").Substring(0, 8)));
        createdAssetPaths.Add(folder);
        var body = MakeMesh("Body", quadCount: 40, subMeshCount: 2, blendShapeCount: 3, withNormalDeltas: false);
        var root = MakeRiggedModelRoot("Base", ("Body", body));
        string path = folder + "/Base.fbx";
        var written = Orbiters.Toolkit.Editor.Meshes.FbxExport.Write(Path.GetFullPath(path),
            new[] { Orbiters.Toolkit.Editor.Meshes.FbxExportMesh.From(root.GetComponentInChildren<SkinnedMeshRenderer>()) }, root.transform);
        Assert.IsNull(written.Error, "The model was written.");
        BlenderExportImport.WriteModelMeta(Path.GetFullPath(path));
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
        importer.isReadable = true;
        importer.meshCompression = ModelImporterMeshCompression.Off;
        importer.SaveAndReimport();

        CustomBaseStatsService.ProgressReporterForTests = (p, msg) => false;
        CustomBaseStatValues Measure()
        {
            var model = CustomBaseStatsService.LoadOriginalModelForStats(path, out string temp);
            try { return CustomBaseStatsService.MeasureMeshList(model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(r => r.sharedMesh).ToList()); }
            finally { CustomBaseStatsService.ReleaseOriginalModelForStats(temp); }
        }

        var shipped = Measure();
        Assert.IsTrue(shipped.downloadBytes.HasValue);

        importer.meshCompression = ModelImporterMeshCompression.High;
        importer.isReadable = false;
        importer.SaveAndReimport();
        var tweaked = Measure();

        Assert.AreEqual(shipped.ramBytes, tweaked.ramBytes, "Read/Write off on the creator's copy moved the original's mesh memory.");
        Assert.AreEqual(shipped.downloadBytes, tweaked.downloadBytes, "Mesh compression on the creator's copy moved the original's compressed size.");
        Assert.AreEqual(shipped.polygons, tweaked.polygons);
        Assert.AreEqual(shipped.blendshapes, tweaked.blendshapes);

        // The temporary import is gone, its parent folder with it.
        string imports = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "originalBaseImports");
        Assert.IsFalse(Directory.Exists(Path.GetFullPath(imports)) && Directory.EnumerateFileSystemEntries(Path.GetFullPath(imports)).Any(),
            "A temporary import of the original was left in the project.");
        Assert.IsFalse(Directory.Exists(Path.GetFullPath(imports)), "An empty originalBaseImports folder was left in the project.");

        // The creator's own settings are left as they set them.
        importer = (ModelImporter)AssetImporter.GetAtPath(path);
        Assert.AreEqual(ModelImporterMeshCompression.High, importer.meshCompression);
        Assert.IsFalse(importer.isReadable);
    }

    [Test]
    public void SplitTwoRendererRelocatedOriginal_PublishAndBackfillMatchByteForByte()
    {
        string testDir = "Assets/MCB_StatsSplitTest_" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetFullPath(testDir));
        createdAssetPaths.Add(testDir);

        // Save original Body and Head meshes + prefab at a relocated path different from metadata's original path.
        var origBodyMesh = MakeMesh("Body", quadCount: 8, subMeshCount: 2, blendShapeCount: 2, withNormalDeltas: false);
        var origHeadMesh = MakeMesh("Head", quadCount: 6, subMeshCount: 1, blendShapeCount: 3, withNormalDeltas: false);
        AssetDatabase.CreateAsset(UnityEngine.Object.Instantiate(origBodyMesh), testDir + "/orig_body.asset");
        AssetDatabase.CreateAsset(UnityEngine.Object.Instantiate(origHeadMesh), testDir + "/orig_head.asset");
        AssetDatabase.SaveAssets();
        var savedOrigBody = AssetDatabase.LoadAssetAtPath<Mesh>(testDir + "/orig_body.asset");
        var savedOrigHead = AssetDatabase.LoadAssetAtPath<Mesh>(testDir + "/orig_head.asset");

        var origTempGo = MakeRiggedModelRoot("OrigModel", ("Body", savedOrigBody), ("Head", savedOrigHead));
        string relocatedOrigUnityPath = testDir + "/RelocatedBase.prefab";
        var origPrefab = PrefabUtility.SaveAsPrefabAsset(origTempGo, relocatedOrigUnityPath);
        Assert.NotNull(origPrefab);
        string relocatedOrigFullPath = Path.GetFullPath(relocatedOrigUnityPath);
        string origHash = ContentHash.Proof(relocatedOrigFullPath);

        // Custom Body + Head with per-mesh dynamic normals selected ONLY on Head/Shape_1 (NOT on Body/Muscle_Chest).
        var customBodyMesh = MakeMesh("Body", quadCount: 14, subMeshCount: 3, blendShapeCount: 4, withNormalDeltas: true);
        var customHeadMesh = MakeMesh("Head", quadCount: 10, subMeshCount: 2, blendShapeCount: 5, withNormalDeltas: true);
        var customRoot = MakeRiggedModelRoot("CustomModel", ("Body", customBodyMesh), ("Head", customHeadMesh));

        var smrPaths = new List<ModelFileSmrPathData>
        {
            new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" },
            new ModelFileSmrPathData { avatarPath = "Head", fbxMeshPath = "Head", meshName = "Head", rendererName = "Head" },
        };

        string stagingDir = testDir + "/staging";
        Directory.CreateDirectory(Path.GetFullPath(stagingDir));
        string binUnityPath = stagingDir + "/01_Base_advancedMesh.bin";
        var perMeshSelection = new List<MeshBlendshapeSelection>
        {
            new MeshBlendshapeSelection { mesh = "Head", names = new List<string> { "Shape_1" } }
        };

        var built = NativeMeshPayloadService.WriteEncryptedPayload(
            relocatedOrigFullPath,
            customRoot,
            smrPaths,
            new FileManagerService(),
            Path.GetFullPath(binUnityPath),
            bakeDynamicNormals: true,
            includeDynamicNormalsBody: false,
            includeDynamicNormalsFlexing: false,
            sourcePoseRoot: origPrefab.transform,
            createDeliveryVariants: true,
            dynamicNormalSelections: perMeshSelection,
            encrypt: true);
        Assert.NotNull(built.parts);
        Assert.AreEqual(2, built.parts.Count, "Two renderers must ship as two split delivery parts.");

        // Authoring sourcePath intentionally differs from relocatedOrigUnityPath to test path override lookup via patch.Source.
        const string authoredSourcePath = "Assets/AuthoringFolder/OriginalBase.fbx";
        var sourceFile = new ModelFileData
        {
            id = 77,
            path = authoredSourcePath,
            hash = origHash,
            type = "FBX",
            role = "SOURCE",
            smrPaths = smrPaths
        };
        var entry = new FileManagerService.ModelFilePackageEntry
        {
            sourceFbxPath = relocatedOrigFullPath,
            localTargetPath = relocatedOrigUnityPath,
            sourceHash = origHash,
            useAdvancedMeshReplacement = true,
            binUnityPath = binUnityPath,
            payloadParts = built.parts,
            smrPaths = smrPaths
        };
        var basePatchFile = new ModelFileData
        {
            path = Path.GetFileName(binUnityPath),
            hash = built.binHash,
            outputHash = built.payloadHash,
            compression = built.payloadCompression,
            type = "BIN",
            role = "PATCH",
            transform = NativeMeshPayloadService.TransformName,
            sourceModelFileId = sourceFile.id,
            metadata = new Dictionary<string, object>
            {
                { "sourcePath", authoredSourcePath },
                { "sourceHash", origHash },
                { NativeMeshPayloadService.PayloadCompressionMetadataKey, built.payloadCompression }
            }
        };
        var expandedFiles = NativeMeshPayloadService.ExpandRendererParts(
            new List<ModelFileData> { basePatchFile },
            new List<FileManagerService.ModelFilePackageEntry> { entry });
        Assert.AreEqual(2, expandedFiles.Length);

        var metadata = new CustomBaseVersion
        {
            assetId = 9001,
            version = "1.0.0",
            sourceVersionKey = "orig-key-1",
            sourceFiles = new[] { sourceFile },
            versionFiles = expandedFiles
        };

        // 1. Publish path (including an avatar-only DirectAsset entry to verify mixed-package parity).
        var avatarOnlyPatch = new ModelFileData
        {
            path = "02_Other avatar.asset",
            type = "PREFAB",
            role = "PATCH",
            transform = ModelFileTransforms.DirectAsset
        };
        var mixedMetadata = new CustomBaseVersion
        {
            assetId = metadata.assetId,
            version = metadata.version,
            sourceVersionKey = metadata.sourceVersionKey,
            sourceFiles = metadata.sourceFiles,
            versionFiles = expandedFiles.Concat(new[] { avatarOnlyPatch }).ToArray()
        };
        var publishStats = CustomBaseStatsService.ComputeForBuiltVersion(
            stagingDir,
            mixedMetadata,
            new List<FileManagerService.ModelFilePackageEntry> { entry },
            out string pubOmission);
        Assert.IsNull(pubOmission);

        // 2. Backfill path (same two split patches with relocated original).
        var backfillPatches = expandedFiles.Select(pf => new VersionActions.VersionModelPatch
        {
            Patch = pf,
            Source = sourceFile,
            AdvancedMesh = true,
            TargetFbxPath = relocatedOrigUnityPath,
            BinPath = MCBUtils.CombineUnityPath(stagingDir, Path.GetFileName(pf.path)),
            OriginalFbxPath = relocatedOrigFullPath
        }).ToList();
        var backfillStats = CustomBaseStatsService.MeasurePatches(backfillPatches, metadata.sourceVersionKey, out string backOmission);
        Assert.IsNull(backOmission);

        // Original is counted ONCE across both split patches: Body (2 shapes, 16 tris, 2 mats) + Head (3 shapes, 12 tris, 1 mat).
        Assert.AreEqual(5, publishStats.original.blendshapes);
        Assert.AreEqual(28, publishStats.original.polygons);
        Assert.AreEqual(3, publishStats.original.materials);
        Assert.AreEqual(9, publishStats.custom.blendshapes);
        Assert.AreEqual(48, publishStats.custom.polygons);
        Assert.AreEqual(5, publishStats.custom.materials);
        Assert.AreEqual("orig-key-1", publishStats.sourceVersionKey);

        // Publish and backfill must match byte-for-byte on every single field.
        Assert.AreEqual(JsonConvert.SerializeObject(publishStats), JsonConvert.SerializeObject(backfillStats));

        // 3. Empty dynamic-normal selection produces smaller custom RAM than per-mesh dynamic normal selection.
        string emptyStagingDir = testDir + "/staging_empty";
        Directory.CreateDirectory(Path.GetFullPath(emptyStagingDir));
        string emptyBinPath = emptyStagingDir + "/01_Base_advancedMesh.bin";
        var builtEmpty = NativeMeshPayloadService.WriteEncryptedPayload(
            relocatedOrigFullPath,
            customRoot,
            smrPaths,
            new FileManagerService(),
            Path.GetFullPath(emptyBinPath),
            bakeDynamicNormals: false,
            includeDynamicNormalsBody: false,
            includeDynamicNormalsFlexing: false,
            sourcePoseRoot: origPrefab.transform,
            createDeliveryVariants: true,
            dynamicNormalSelections: null,
            encrypt: true);
        var entryEmpty = new FileManagerService.ModelFilePackageEntry
        {
            sourceFbxPath = relocatedOrigFullPath,
            localTargetPath = relocatedOrigUnityPath,
            sourceHash = origHash,
            useAdvancedMeshReplacement = true,
            binUnityPath = emptyBinPath,
            payloadParts = builtEmpty.parts,
            smrPaths = smrPaths
        };
        var expandedEmpty = NativeMeshPayloadService.ExpandRendererParts(
            new List<ModelFileData>
            {
                new ModelFileData
                {
                    path = Path.GetFileName(emptyBinPath),
                    hash = builtEmpty.binHash,
                    outputHash = builtEmpty.payloadHash,
                    compression = builtEmpty.payloadCompression,
                    type = "BIN",
                    role = "PATCH",
                    transform = NativeMeshPayloadService.TransformName,
                    sourceModelFileId = sourceFile.id,
                    metadata = new Dictionary<string, object>
                    {
                        { "sourcePath", authoredSourcePath },
                        { "sourceHash", origHash },
                        { NativeMeshPayloadService.PayloadCompressionMetadataKey, builtEmpty.payloadCompression }
                    }
                }
            },
            new List<FileManagerService.ModelFilePackageEntry> { entryEmpty });
        var emptyMeta = new CustomBaseVersion
        {
            assetId = 9001,
            version = "1.0.0",
            sourceFiles = new[] { sourceFile },
            versionFiles = expandedEmpty
        };
        var emptySelectionStats = CustomBaseStatsService.ComputeForBuiltVersion(
            emptyStagingDir,
            emptyMeta,
            new List<FileManagerService.ModelFilePackageEntry> { entryEmpty },
            out _);
        Assert.Less(emptySelectionStats.custom.ramBytes, publishStats.custom.ramBytes,
            "Per-mesh dynamic normal selection on Head must be reflected in the measured generated mesh RAM.");

        // 4. Original file hash mismatch is rejected.
        var badSource = new ModelFileData
        {
            id = 77,
            path = authoredSourcePath,
            hash = new string('0', 64),
            type = "FBX",
            role = "SOURCE",
            smrPaths = smrPaths
        };
        var badPatches = backfillPatches.Select(p => new VersionActions.VersionModelPatch
        {
            Patch = p.Patch,
            Source = badSource,
            AdvancedMesh = true,
            TargetFbxPath = p.TargetFbxPath,
            BinPath = p.BinPath,
            OriginalFbxPath = p.OriginalFbxPath
        }).ToList();
        Assert.Throws<InvalidDataException>(() => CustomBaseStatsService.MeasurePatches(badPatches, null, out _));
    }

    [Test]
    public void PopulateBuiltVersionStatsSafe_UnavailableOriginalAndFailedCleanupNeverFailBuild()
    {
        // 1. Missing original model: must NOT throw, omits stats, explains why in Publish preview.
        var metadata = new CustomBaseVersion
        {
            version = "1.0.0",
            sourceFiles = new[]
            {
                new ModelFileData { id = 1, path = "Assets/DoesNotExist/MissingBase.fbx", hash = new string('a', 64), type = "FBX", role = "SOURCE" }
            },
            versionFiles = new[]
            {
                new ModelFileData
                {
                    path = "01_MissingBase_advancedMesh.bin",
                    type = "BIN",
                    role = "PATCH",
                    transform = NativeMeshPayloadService.TransformName,
                    sourceModelFileId = 1,
                    metadata = new Dictionary<string, object>
                    {
                        { "sourcePath", "Assets/DoesNotExist/MissingBase.fbx" },
                        { "sourceHash", new string('a', 64) }
                    }
                }
            }
        };
        var missingEntry = new FileManagerService.ModelFilePackageEntry
        {
            sourceFbxPath = "Assets/DoesNotExist/MissingBase.fbx",
            localTargetPath = "Assets/DoesNotExist/MissingBase.fbx",
            sourceHash = new string('a', 64),
            useAdvancedMeshReplacement = true
        };

        Assert.DoesNotThrow(() => CustomBaseStatsService.PopulateBuiltVersionStatsSafe(
            "Assets/DoesNotExist/staging",
            metadata,
            new List<FileManagerService.ModelFilePackageEntry> { missingEntry }));
        Assert.IsNull(metadata.stats);
        StringAssert.Contains("MissingBase.fbx", metadata.statsUnavailableReason);

        string preview = CustomBaseStatsService.FormatPublishPreview(metadata, out var msgType);
        Assert.AreEqual(HelpBoxMessageType.Warning, msgType);
        StringAssert.Contains("No base stats will be sent", preview);
        StringAssert.Contains("MissingBase.fbx", preview);

        // 2. Temporary cleanup failure must NOT escape or fail measurement.
        var origMesh = MakeMesh("Body", quadCount: 6, subMeshCount: 1, blendShapeCount: 2, withNormalDeltas: false);
        var customMesh = MakeMesh("Body", quadCount: 10, subMeshCount: 1, blendShapeCount: 3, withNormalDeltas: false);
        var origRoot = MakeModelRoot("Orig", ("Body", origMesh, null));
        var customRoot = MakeModelRoot("Custom", ("Body", customMesh, null));
        var bindings = new[] { new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" } };

        int cleanupAttempts = 0;
        CustomBaseStatsService.TempFolderCleanerForTests = path =>
        {
            cleanupAttempts++;
            throw new IOException("Simulated locked temporary folder.");
        };

        try
        {
            Assert.DoesNotThrow(() => CustomBaseStatsService.MeasureModelPair(
                origRoot, customRoot, bindings, false, null, out var o, out var c, out _));
            Assert.Greater(cleanupAttempts, 0);
        }
        finally
        {
            CustomBaseStatsService.TempFolderCleanerForTests = null;
            // Actually clean up the temp folder our throwing test hook skipped.
            string tempRoot = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "statsBundleTemp");
            FileManagerService.DeleteTemporaryImport(tempRoot);
        }
    }

    [Test]
    public void SanitizeForServerBounds_OmitsOutOfRangeDownloadOrStatsWithoutRejectingUpload()
    {
        // Out-of-range downloadBytes omits only downloadBytes while keeping counts and RAM.
        var hugeDownload = CustomBaseStats.FromComparison(
            new CustomBaseStatValues { blendshapes = 10, polygons = 1000, materials = 2, downloadBytes = 1000000L, ramBytes = 5000000L },
            new CustomBaseStatValues { blendshapes = 20, polygons = 2000, materials = 3, downloadBytes = CustomBaseStatsService.MaxServerDownloadBytes + 1024L, ramBytes = 8000000L });
        string reason = null;
        var sanitized = CustomBaseStatsService.SanitizeForServerBounds(hugeDownload, ref reason);
        Assert.NotNull(sanitized);
        Assert.IsFalse(sanitized.original.downloadBytes.HasValue);
        Assert.IsFalse(sanitized.custom.downloadBytes.HasValue);
        Assert.IsFalse(sanitized.delta.downloadBytes.HasValue);
        Assert.AreEqual(2000, sanitized.custom.polygons);
        Assert.IsNotEmpty(reason);

        string summary = CustomBaseStatsService.FormatCompactSummary(sanitized);
        StringAssert.Contains("Triangles", summary);
        StringAssert.Contains("Material slots", summary);
        StringAssert.Contains("Compressed base meshes omitted", summary);
        StringAssert.Contains("Loaded mesh memory", summary);

        // Out-of-range required count omits the entire comparison.
        var hugePolys = CustomBaseStats.FromComparison(
            new CustomBaseStatValues { blendshapes = 10, polygons = 1000, materials = 2, downloadBytes = 1000L, ramBytes = 5000L },
            new CustomBaseStatValues { blendshapes = 20, polygons = CustomBaseStatsService.MaxServerPolygons + 1, materials = 3, downloadBytes = 2000L, ramBytes = 8000L });
        string polyReason = null;
        Assert.IsNull(CustomBaseStatsService.SanitizeForServerBounds(hugePolys, ref polyReason));
        Assert.IsNotEmpty(polyReason);
    }

    [Test]
    public void BackfillStatsRequestSendsOnlyStatsAndRevision_AndRejectsOldServerResponseWithoutStats()
    {
        var stats = CustomBaseStats.FromComparison(
            new CustomBaseStatValues { blendshapes = 100, polygons = 20000, materials = 2, downloadBytes = 1000000L, ramBytes = 5000000L },
            new CustomBaseStatValues { blendshapes = 140, polygons = 30000, materials = 3, downloadBytes = 1800000L, ramBytes = 8000000L },
            "orig-v1");

        // Request body carries ONLY stats and revision.
        var payload = NetworkService.BuildCreatorVersionStatsRequest(stats, revision: 3);
        var json = Newtonsoft.Json.Linq.JObject.Parse(JsonConvert.SerializeObject(payload));
        CollectionAssert.AreEquivalent(new[] { "stats", "revision" }, json.Properties().Select(p => p.Name).ToArray());
        Assert.AreEqual(3, (int)json["revision"]);

        var defaultRevJson = Newtonsoft.Json.Linq.JObject.Parse(JsonConvert.SerializeObject(NetworkService.BuildCreatorVersionStatsRequest(stats, revision: 0)));
        Assert.AreEqual(1, (int)defaultRevJson["revision"]);

        // An older server that ignores stats returns version with stats == null -> reported clearly as unsupported.
        var oldServer = NetworkService.ValidateCreatorVersionStatsResponse(new CustomBaseVersion { id = 12, version = "1.0.0", stats = null }, stats);
        Assert.IsFalse(oldServer.success);
        StringAssert.Contains("does not store base stats yet", oldServer.error);

        // Updated server returns stored stats -> success.
        var okServer = NetworkService.ValidateCreatorVersionStatsResponse(new CustomBaseVersion { id = 12, version = "1.0.0", stats = stats, revision = 3 }, stats);
        Assert.IsTrue(okServer.success);
        Assert.NotNull(okServer.version.stats);
    }

    [Test]
    public void RefusedStatsSubmitShowsTheServersSentenceOnly_FailuresKeepTheirDetails()
    {
        // A refusal (stale revision, bad request) is the server's own sentence, without status code or raw JSON.
        const string replaced = "This version was replaced. Refresh it before submitting base stats.";
        Assert.AreEqual(replaced, NetworkService.StatsUpdateError(400, replaced, "{\"error\":\"" + replaced + "\"}"));
        Assert.AreEqual(replaced, NetworkService.StatsUpdateError(400, "Bad Request", "{\"error\":\"" + replaced + "\"}"));

        // Anything else keeps the status and the body so the problem can be reported.
        string broken = NetworkService.StatsUpdateError(502, "Bad Gateway", "<html>upstream</html>");
        StringAssert.Contains("[502]", broken);
        StringAssert.Contains("upstream", broken);
    }

    [Test]
    public void PersistentSavedAssetMeshesWithNotEditableHideFlags_MeasureCleanlyAndLeaveNoTempArtifacts()
    {
        string fixtureDir = "Assets/MCB_StatsPersistentTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string tempRootUnityPath = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "statsBundleTemp");
        string tempRootFullPath = Path.GetFullPath(tempRootUnityPath);
        if (Directory.Exists(tempRootFullPath))
        {
            FileManagerService.DeleteTemporaryImport(tempRootUnityPath);
        }

        try
        {
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(fixtureDir));
            string origAssetPath = fixtureDir + "/OrigPersistent.asset";
            string customAssetPath = fixtureDir + "/CustomPersistent.asset";

            var origRaw = MakeMesh("Body", quadCount: 16, subMeshCount: 1, blendShapeCount: 3, withNormalDeltas: false);
            var customRaw = MakeMesh("Body", quadCount: 28, subMeshCount: 2, blendShapeCount: 6, withNormalDeltas: true);
            AssetDatabase.CreateAsset(origRaw, origAssetPath);
            AssetDatabase.CreateAsset(customRaw, customAssetPath);
            created.Remove(origRaw);
            created.Remove(customRaw);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            var origPersistent = AssetDatabase.LoadAssetAtPath<Mesh>(origAssetPath);
            var customPersistent = AssetDatabase.LoadAssetAtPath<Mesh>(customAssetPath);
            Assert.NotNull(origPersistent);
            Assert.NotNull(customPersistent);
            Assert.IsTrue(EditorUtility.IsPersistent(origPersistent));
            Assert.IsTrue(EditorUtility.IsPersistent(customPersistent));

            // Simulate read-only imported FBX sub-asset hideFlags.
            origPersistent.hideFlags = HideFlags.NotEditable;
            customPersistent.hideFlags = HideFlags.NotEditable;

            var origRoot = MakeModelRoot("OrigPersistentRoot", ("Body", origPersistent, null));
            var customRoot = MakeModelRoot("CustomPersistentRoot", ("Body", customPersistent, null));
            var bindings = new[]
            {
                new ModelFileSmrPathData { avatarPath = "Body", fbxMeshPath = "Body", meshName = "Body", rendererName = "Body" }
            };

            string reason;
            CustomBaseStatsService.MeasureModelPair(
                origRoot, customRoot, bindings,
                stripNonDynamicCustomNormals: true,
                keepDynamicNormalShape: null,
                out var origStats, out var customStats, out reason);

            Assert.NotNull(origStats, "Expected persistent saved-asset measurement to succeed, got: " + reason);
            Assert.NotNull(customStats, "Expected persistent saved-asset measurement to succeed, got: " + reason);
            Assert.IsTrue(origStats.downloadBytes.HasValue, "Expected original measured bundle size.");
            Assert.IsTrue(customStats.downloadBytes.HasValue, "Expected custom measured bundle size.");
            Assert.Greater(origStats.downloadBytes.Value, 0L);
            Assert.Greater(customStats.downloadBytes.Value, origStats.downloadBytes.Value);
            Assert.IsTrue(EditorUtility.IsPersistent(origPersistent), "Original persistent asset must remain untouched.");
            Assert.IsTrue(EditorUtility.IsPersistent(customPersistent), "Custom persistent asset must remain untouched.");
            Assert.IsFalse(Directory.Exists(tempRootFullPath), "Temporary stats bundle folder must be removed.");
            Assert.IsFalse(File.Exists(tempRootFullPath + ".meta"), "Temporary stats bundle .meta must be removed.");
        }
        finally
        {
            if (AssetDatabase.IsValidFolder(fixtureDir))
            {
                AssetDatabase.DeleteAsset(fixtureDir);
            }
            string fullFixtureDir = Path.GetFullPath(fixtureDir);
            if (Directory.Exists(fullFixtureDir)) Directory.Delete(fullFixtureDir, true);
            if (File.Exists(fullFixtureDir + ".meta")) File.Delete(fullFixtureDir + ".meta");
        }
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

        Assert.IsTrue(stats.original.downloadBytes.HasValue);
        Assert.IsTrue(stats.custom.downloadBytes.HasValue);
        Assert.IsTrue(stats.delta.downloadBytes.HasValue);
        Assert.Greater(stats.custom.downloadBytes.Value, stats.original.downloadBytes.Value);
        Assert.AreEqual(stats.custom.downloadBytes.Value - stats.original.downloadBytes.Value, stats.delta.downloadBytes.Value);
        Assert.Greater(stats.custom.ramBytes, stats.original.ramBytes);
        Assert.AreEqual(stats.custom.ramBytes - stats.original.ramBytes, stats.delta.ramBytes);

        // Reverse comparison verifies negative deltas.
        CustomBaseStatsService.MeasureModelPair(customRoot, origRoot, smrPaths, stripNonDynamicCustomNormals: true, keepDynamicNormalShape: null, out var heavyOrig, out var lighterCustom);
        var negStats = CustomBaseStats.FromComparison(heavyOrig, lighterCustom);
        Assert.AreEqual(-3, negStats.delta.blendshapes);
        Assert.AreEqual(-12, negStats.delta.polygons);
        Assert.AreEqual(-1, negStats.delta.materials);
        Assert.IsTrue(negStats.delta.downloadBytes.HasValue);
        Assert.Less(negStats.delta.downloadBytes.Value, 0L);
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
        Assert.IsTrue(allStripped.downloadBytes.HasValue);
        Assert.IsTrue(keepMuscle.downloadBytes.HasValue);
        Assert.IsTrue(unstripped.downloadBytes.HasValue);
        Assert.Less(allStripped.downloadBytes.Value, keepMuscle.downloadBytes.Value);
        Assert.Less(keepMuscle.downloadBytes.Value, unstripped.downloadBytes.Value);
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

    // Preparing the measurement only adds and removes its own temporary meshes: it never refreshes the project (which
    // imports the creator's other pending files and can reload scripts mid-build) and never saves their unsaved assets.
    // Unity's BuildAssetBundles itself refreshes and saves before building, so the bundle build is stubbed here.
    [Test]
    public void MeasuringBundleSizesLeavesTheRestOfTheProjectAlone()
    {
        string fixtureDir = "Assets/MCB_StatsUntouched_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string fullFixtureDir = Path.GetFullPath(fixtureDir);
        string pendingDir = fixtureDir + "_pending";
        string fullPendingDir = Path.GetFullPath(pendingDir);
        try
        {
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(fixtureDir));
            string materialPath = fixtureDir + "/Unsaved.mat";
            var material = new Material(Shader.Find("Standard")) { color = Color.red };
            AssetDatabase.CreateAsset(material, materialPath);
            AssetDatabase.SaveAssets();
            string savedMaterialText = File.ReadAllText(Path.GetFullPath(materialPath));
            material.color = Color.green;
            EditorUtility.SetDirty(material);

            // A file the creator wrote outside Unity and that Unity has not imported yet.
            Directory.CreateDirectory(fullPendingDir);
            File.WriteAllText(Path.Combine(fullPendingDir, "pending.txt"), "not imported");

            var mesh = MakeMesh("Body", quadCount: 12, subMeshCount: 1, blendShapeCount: 2, withNormalDeltas: false);
            string[] builtAssets = null;
            CustomBaseStatsService.BundleBuilderForTests = (outDir, builds, options, target) =>
            {
                builtAssets = builds.SelectMany(b => b.assetNames).ToArray();
                return null;
            };
            bool measured = CustomBaseStatsService.TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { new[] { mesh } },
                out long[] sizes, out string reason, showProgress: false);

            Assert.IsFalse(measured);
            Assert.AreEqual(1, builtAssets?.Length, "The mesh was not handed to the bundle build.");
            Assert.IsNull(AssetDatabase.LoadMainAssetAtPath(builtAssets[0]), "The temporary mesh was left in the project.");
            Assert.IsFalse(File.Exists(Path.GetFullPath(builtAssets[0])), "The temporary mesh file was left in the project.");
            Assert.IsEmpty(AssetDatabase.AssetPathToGUID(pendingDir + "/pending.txt", AssetPathToGUIDOptions.OnlyExistingAssets), "A pending file of the project was imported.");
            Assert.IsFalse(File.Exists(fullPendingDir + ".meta"), "A pending folder of the project was imported.");
            Assert.AreEqual(savedMaterialText, File.ReadAllText(Path.GetFullPath(materialPath)), "An unsaved asset of the project was saved.");
        }
        finally
        {
            if (AssetDatabase.IsValidFolder(fixtureDir)) AssetDatabase.DeleteAsset(fixtureDir);
            if (Directory.Exists(fullFixtureDir)) Directory.Delete(fullFixtureDir, true);
            if (File.Exists(fullFixtureDir + ".meta")) File.Delete(fullFixtureDir + ".meta");
            if (AssetDatabase.IsValidFolder(pendingDir)) AssetDatabase.DeleteAsset(pendingDir);
            if (Directory.Exists(fullPendingDir)) Directory.Delete(fullPendingDir, true);
            if (File.Exists(fullPendingDir + ".meta")) File.Delete(fullPendingDir + ".meta");
        }
    }

    // A measurement cut short by an editor crash leaves its temporary meshes and readable model copies in the project:
    // the next editor start removes them, and nothing else in the generated folder.
    [Test]
    public void LeftoversOfAnInterruptedMeasurementAreRemovedAtTheNextStart()
    {
        string generated = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated");
        string bundleWork = MCBUtils.CombineUnityPath(generated, "statsBundleTemp", "work");
        string readableCopy = MCBUtils.CombineUnityPath(generated, "statsTemp", Guid.NewGuid().ToString("N"));
        string keptFolder = MCBUtils.CombineUnityPath(generated, "statsKeep_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(Path.GetFullPath(bundleWork));
        Directory.CreateDirectory(Path.GetFullPath(readableCopy));
        Directory.CreateDirectory(Path.GetFullPath(keptFolder));
        File.WriteAllText(Path.GetFullPath(bundleWork + "/g1_m0.asset"), "left by a crash");
        File.WriteAllText(Path.GetFullPath(readableCopy + "/Body.fbx"), "left by a crash");
        File.WriteAllText(Path.GetFullPath(keptFolder + "/keep.txt"), "creator file");
        try
        {
            CustomBaseStatsService.CleanUpInterruptedMeasurements();

            foreach (string folder in new[] { MCBUtils.CombineUnityPath(generated, "statsBundleTemp"), MCBUtils.CombineUnityPath(generated, "statsTemp") })
            {
                Assert.IsFalse(Directory.Exists(Path.GetFullPath(folder)), folder + " was left in the project.");
                Assert.IsFalse(File.Exists(Path.GetFullPath(folder) + ".meta"), folder + ".meta was left in the project.");
            }
            Assert.IsTrue(File.Exists(Path.GetFullPath(keptFolder + "/keep.txt")));
        }
        finally
        {
            string fullKept = Path.GetFullPath(keptFolder);
            if (Directory.Exists(fullKept)) Directory.Delete(fullKept, true);
            if (File.Exists(fullKept + ".meta")) File.Delete(fullKept + ".meta");
            foreach (string folder in new[] { "statsBundleTemp", "statsTemp" })
            {
                string full = Path.GetFullPath(MCBUtils.CombineUnityPath(generated, folder));
                if (Directory.Exists(full)) Directory.Delete(full, true);
                if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
            }
        }
    }

    [Test]
    public void StartupCleanupRemovesStaleStatsBundleFoldersFromTempOnly()
    {
        // A killed measurement leaves its LZMA output folder in the system temp folder, outside the project.
        string root = Path.Combine(Path.GetTempPath(), "mcb-stats-cleanup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            string stale = Path.Combine(root, "mcb_stats_bundle_" + Guid.NewGuid().ToString("N"));
            string recent = Path.Combine(root, "mcb_stats_bundle_" + Guid.NewGuid().ToString("N"));
            string other = Path.Combine(root, "someone_else_" + Guid.NewGuid().ToString("N"));
            foreach (var dir in new[] { stale, recent, other })
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "bundle"), "x");
                Directory.SetLastWriteTimeUtc(dir, now.AddDays(-2));
            }
            // Another editor may be measuring right now: a folder written recently stays.
            Directory.SetLastWriteTimeUtc(recent, now.AddMinutes(-30));

            CustomBaseStatsService.CleanUpStaleStatsBundleFolders(root, now);

            Assert.IsFalse(Directory.Exists(stale), "A stale stats bundle folder was left in temp.");
            Assert.IsTrue(Directory.Exists(recent), "A folder another editor may be using was removed.");
            Assert.IsTrue(Directory.Exists(other), "A folder MCB did not create was removed.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // Ultirex V5.1's body (129,368 vertices x 503 blendshapes: 664 MB of data, about 2.3 GB as text) crashed Unity in its
    // YAML writer when MCB 1.15.0-1.15.2 wrote it as a temporary asset to measure its download size: the build died with the
    // editor. A mesh over the limit is never copied, written or bundled; the counts and memory are still measured and the
    // download size is missing.
    [Test]
    public void AMeshTooLargeToMeasureIsNeverCopiedAndItsDownloadSizeIsMissing()
    {
        var origMesh = MakeMesh("Body", quadCount: 10, subMeshCount: 1, blendShapeCount: 2, withNormalDeltas: false);
        var customMesh = MakeMesh("Body", quadCount: 40, subMeshCount: 2, blendShapeCount: 30, withNormalDeltas: true);
        created.Add(origMesh); created.Add(customMesh);
        long customBytes = CustomBaseStatsService.WrittenBytesEstimate(customMesh);
        Assert.Greater(customBytes, CustomBaseStatsService.WrittenBytesEstimate(origMesh));
        CustomBaseStatsService.MaxMeasurableMeshBytesForTests = customBytes - 1;
        int builds = 0;
        CustomBaseStatsService.BundleBuilderForTests = (outDir, b, opts, target) => { builds++; return null; };
        CustomBaseStatsService.ProgressReporterForTests = (p, msg) => false;
        int meshesBefore = Resources.FindObjectsOfTypeAll<Mesh>().Length;

        CustomBaseStatsService.MeasureMeshPair(new[] { origMesh }, new[] { customMesh }, false, null, true,
            out var orig, out var custom, out string reason);

        Assert.AreEqual(0, builds, "A mesh over the limit was written and bundled.");
        Assert.AreEqual(meshesBefore, Resources.FindObjectsOfTypeAll<Mesh>().Length, "A mesh over the limit was copied.");
        Assert.IsNull(orig.downloadBytes);
        Assert.IsNull(custom.downloadBytes);
        Assert.AreEqual(2, orig.blendshapes);
        Assert.AreEqual(30, custom.blendshapes);
        Assert.AreEqual(80, custom.polygons);
        Assert.Greater(custom.ramBytes, orig.ramBytes);
        StringAssert.StartsWith(CustomBaseStatsService.DownloadNotMeasured, reason);
        StringAssert.Contains("'Body'", reason);
        StringAssert.Contains("30 blendshapes", reason);
        Assert.AreEqual("Body", CustomBaseStatsService.ShownName(new Mesh { name = "Body_raw:aa1700e5" }));

        // The window says it, and the server is sent no download size at all (missing, never zero).
        var stats = CustomBaseStats.FromComparison(orig, custom);
        var version = new CustomBaseVersion { version = "1.0.0", stats = stats, statsUnavailableReason = reason };
        string preview = CustomBaseStatsService.FormatPublishPreview(version, out var type);
        Assert.AreEqual(HelpBoxMessageType.Warning, type);
        StringAssert.Contains("The download size could not be measured for this version", preview);
        StringAssert.Contains("Compressed base meshes omitted", preview);
        string json = JsonConvert.SerializeObject(stats);
        StringAssert.DoesNotContain("downloadBytes", json);
        string ignored = null;
        Assert.IsNotNull(CustomBaseStatsService.SanitizeForServerBounds(stats, ref ignored), "The other figures must still be sent.");
    }

    // Two meshes under the limit each can still be too much together.
    [Test]
    public void MeshesTooLargeTogetherAreNotMeasured()
    {
        var a = MakeMesh("A", quadCount: 20, subMeshCount: 1, blendShapeCount: 10, withNormalDeltas: true);
        var b = MakeMesh("B", quadCount: 20, subMeshCount: 1, blendShapeCount: 10, withNormalDeltas: true);
        created.Add(a); created.Add(b);
        long each = CustomBaseStatsService.MeshDataBytes(a);
        CustomBaseStatsService.MaxMeasurableTotalBytesForTests = each + each / 2;
        int builds = 0;
        CustomBaseStatsService.BundleBuilderForTests = (outDir, x, opts, target) => { builds++; return null; };

        bool measured = CustomBaseStatsService.TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { new[] { a }, new[] { b } },
            out _, out string reason, showProgress: false);

        Assert.IsFalse(measured);
        Assert.AreEqual(0, builds);
        StringAssert.Contains("together", reason);
    }

    // The limit is checked against what the temporary file would weigh, never less than the real file: a mesh with
    // full-precision deltas on every vertex, written the way the measurement writes it, in this project's format.
    [Test]
    public void TheWrittenSizeEstimateIsNeverBelowTheRealFileAndTheMeasuringRecordIsGoneAfterwards()
    {
        var mesh = MakeMesh("Body", quadCount: 250, subMeshCount: 2, blendShapeCount: 4, withNormalDeltas: true);
        created.Add(mesh);
        int n = mesh.vertexCount;
        var rng = new System.Random(7);
        float Noise() => (float)((rng.NextDouble() - 0.5) * 0.000246813579);
        var dv = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
        for (int shape = 0; shape < 3; shape++)
        {
            for (int v = 0; v < n; v++)
            {
                dv[v] = new Vector3(Noise(), Noise(), Noise());
                dn[v] = new Vector3(Noise(), Noise(), Noise());
                dt[v] = new Vector3(Noise(), Noise(), Noise());
            }
            mesh.AddBlendShapeFrame("Noisy" + shape, 100f, dv, dn, dt);
        }
        long estimate = CustomBaseStatsService.WrittenBytesEstimate(mesh);

        string recording = Path.Combine(CustomBaseStatsService.MeasuringRecordFolderForTests, "BaseStatsMeasuring.txt");
        long written = -1; bool recordedWhileMeasuring = false;
        CustomBaseStatsService.BundleBuilderForTests = (outDir, builds, opts, target) =>
        {
            written = new FileInfo(Path.GetFullPath(builds[0].assetNames[0])).Length;
            recordedWhileMeasuring = File.Exists(recording);
            return null;
        };

        CustomBaseStatsService.TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { new[] { mesh } }, out _, out _, showProgress: false);

        Assert.Greater(written, 0, "Nothing was handed to the bundle build.");
        Assert.GreaterOrEqual(estimate, written, $"Estimated {estimate} bytes for a {written}-byte file ({EditorSettings.serializationMode}).");
        Assert.Less(estimate, written * 3, "The estimate is so high it would refuse ordinary bases.");
        Assert.IsTrue(recordedWhileMeasuring, "No record says a measurement is running.");
        Assert.IsFalse(File.Exists(recording), "The record outlived the measurement.");
    }

    // If Unity dies while measuring anyway, the next editor start finds the record: those meshes are not measured again,
    // so the creator's next build goes through. Other meshes are still measured.
    [Test]
    public void MeshesWhoseMeasurementStoppedUnityAreNotMeasuredAgain()
    {
        var body = MakeMesh("Body", quadCount: 12, subMeshCount: 1, blendShapeCount: 3, withNormalDeltas: true);
        var other = MakeMesh("Other", quadCount: 8, subMeshCount: 1, blendShapeCount: 1, withNormalDeltas: false);
        created.Add(body); created.Add(other);
        var groups = new IReadOnlyList<Mesh>[] { new[] { body } };
        Assert.IsNull(CustomBaseStatsService.OverMeasurableLimit(groups, null, out string fingerprint));
        Directory.CreateDirectory(CustomBaseStatsService.MeasuringRecordFolderForTests);
        File.WriteAllText(Path.Combine(CustomBaseStatsService.MeasuringRecordFolderForTests, "BaseStatsMeasuring.txt"), fingerprint);

        CustomBaseStatsService.RememberInterruptedMeasurement();

        int builds = 0;
        CustomBaseStatsService.BundleBuilderForTests = (outDir, x, opts, target) => { builds++; return null; };
        Assert.IsFalse(CustomBaseStatsService.TryMeasureMeshBundles(groups, out _, out string reason, showProgress: false));
        Assert.AreEqual(0, builds);
        StringAssert.Contains("stopped Unity", reason);

        CustomBaseStatsService.TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { new[] { other } }, out _, out _, showProgress: false);
        Assert.AreEqual(1, builds, "Other meshes must still be measured.");
    }

    // A measurement Unity died in left the original model's readable copy (generated/originalBaseImports), the decoded
    // FBX in the system's temp folder and its import (advancedMeshBuildTemp/externalFbxImports) behind: the next start only
    // removed the stats folders. Each is listed before it is written, and only those are removed: the import folders are
    // shared with installs.
    [Test]
    public void TheModelCopiesAndDecodedFbxOfAMeasurementUnityDiedInAreRemovedAtTheNextStart()
    {
        string generated = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated");
        string copyFolder = MCBUtils.CombineUnityPath(generated, "originalBaseImports", Guid.NewGuid().ToString("N"));
        string importFolder = MCBUtils.CombineUnityPath(generated, "advancedMeshBuildTemp", "externalFbxImports");
        string import = MCBUtils.CombineUnityPath(importFolder, "Body_" + Guid.NewGuid().ToString("N") + ".fbx");
        string installsImport = MCBUtils.CombineUnityPath(importFolder, "Install_" + Guid.NewGuid().ToString("N") + ".fbx");
        string decoded = Path.Combine(Path.GetTempPath(), "mcb_stats_" + Guid.NewGuid().ToString("N") + ".fbx");
        string importFolderExisted = Directory.Exists(Path.GetFullPath(importFolder)) ? "yes" : null;
        try
        {
            var owned = new StatsTemporaryFiles(CustomBaseStatsService.MeasuringRecordFolderForTests);
            owned.Folder(copyFolder);
            Directory.CreateDirectory(Path.GetFullPath(copyFolder));
            File.WriteAllText(Path.GetFullPath(copyFolder + "/Body.fbx"), "left by a crash");
            owned.File(decoded);
            File.WriteAllText(decoded, "left by a crash");
            owned.Import(import);
            Directory.CreateDirectory(Path.GetFullPath(importFolder));
            File.WriteAllText(Path.GetFullPath(import), "left by a crash");
            File.WriteAllText(Path.GetFullPath(import) + ".meta", "fileFormatVersion: 2");
            File.WriteAllText(Path.GetFullPath(installsImport), "an install's import, in progress");
            // Unity dies here: no Release.

            CustomBaseStatsService.CleanUpInterruptedMeasurements();

            Assert.IsFalse(Directory.Exists(Path.GetFullPath(copyFolder)), "the model copy");
            Assert.IsFalse(File.Exists(decoded), "the decoded FBX in the system's temp folder");
            Assert.IsFalse(File.Exists(Path.GetFullPath(import)), "its import");
            Assert.IsFalse(File.Exists(Path.GetFullPath(import) + ".meta"));
            Assert.IsTrue(File.Exists(Path.GetFullPath(installsImport)), "what an install imports there is not the measurement's");
            Assert.AreEqual(0, StatsTemporaryFiles.Recover(CustomBaseStatsService.MeasuringRecordFolderForTests), "the list is gone with them");
        }
        finally
        {
            if (File.Exists(decoded)) File.Delete(decoded);
            foreach (string path in new[] { import, installsImport })
            {
                if (File.Exists(Path.GetFullPath(path))) File.Delete(Path.GetFullPath(path));
                if (File.Exists(Path.GetFullPath(path) + ".meta")) File.Delete(Path.GetFullPath(path) + ".meta");
            }
            string fullCopy = Path.GetFullPath(copyFolder);
            if (Directory.Exists(fullCopy)) Directory.Delete(fullCopy, true);
            if (File.Exists(fullCopy + ".meta")) File.Delete(fullCopy + ".meta");
            if (importFolderExisted == null && Directory.Exists(Path.GetFullPath(importFolder)) && !Directory.EnumerateFileSystemEntries(Path.GetFullPath(importFolder)).Any())
                Directory.Delete(Path.GetFullPath(importFolder));
        }
    }

    // A measurement whose preparation (imports, generated meshes, their scans) stopped Unity was tried again at every
    // build, and stopped it again: only the bundling was recorded. Now the preparation is too.
    [Test]
    public void APreparationThatStoppedUnityIsNotTriedAgainAndAnOrdinaryFailureIsNotHeldAgainstIt()
    {
        string bin = Path.Combine(Path.GetTempPath(), "mcb_stats_patch_" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllText(bin, "patch");
        try
        {
            var patches = new List<VersionActions.VersionModelPatch>
            {
                new VersionActions.VersionModelPatch { Patch = new ModelFileData { path = "Body.patch" }, BinPath = bin, TargetFbxPath = "Assets/NoSuch/Body.fbx" }
            };
            string fingerprint = CustomBaseStatsService.PreparationFingerprint(patches, "v1");
            Assert.AreEqual(fingerprint, CustomBaseStatsService.PreparationFingerprint(patches, "v1"), "the same input, the same fingerprint");

            // An ordinary failure while preparing (the original model is missing): nothing recorded against these meshes.
            var failed = Assert.Catch(() => CustomBaseStatsService.MeasurePatches(patches, "v1", out _));
            StringAssert.DoesNotContain("stopped Unity", failed.Message);
            CustomBaseStatsService.RememberInterruptedMeasurement();
            Assert.IsFalse(CustomBaseStatsService.StoppedUnityBefore(fingerprint));

            // Unity died while preparing them (the record of the preparation is still there at the next start).
            Directory.CreateDirectory(CustomBaseStatsService.MeasuringRecordFolderForTests);
            File.WriteAllText(Path.Combine(CustomBaseStatsService.MeasuringRecordFolderForTests, "BaseStatsMeasuring.txt"), fingerprint);
            CustomBaseStatsService.RememberInterruptedMeasurement();
            var refused = Assert.Throws<InvalidOperationException>(() => CustomBaseStatsService.MeasurePatches(patches, "v1", out _));
            StringAssert.Contains("preparing its meshes stopped Unity the last time", refused.Message);
        }
        finally { if (File.Exists(bin)) File.Delete(bin); }
    }
}
