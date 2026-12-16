using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRFixIt.XR;

namespace XRFixIt.EditorTools
{
    /// <summary>
    /// Splits merged multi-screw meshes (Battery_Screws = 4 screws, Thermal_Screws = 5 screws)
    /// into individual centered mesh assets and individual LaptopDisassemblyPart GameObjects
    /// inside Assets/Prefabs/Laptop_LOQ15IRX9.prefab.
    /// </summary>
    public static class SplitLaptopScrewsUtility
    {
        private const string PrefabPath = "Assets/Prefabs/Laptop_LOQ15IRX9.prefab";
        private const string ParentArtDir = "Assets/Art/Props/Laptop_LOQ15IRX9";
        private const string OutputFolderName = "SplitScrews";
        private const string OutputDir = ParentArtDir + "/" + OutputFolderName;

        private sealed class ScrewCluster
        {
            public Vector3 LocalCenter;
            public Bounds LocalBounds;
            public readonly List<int> VertexIndices = new List<int>();
        }

        [MenuItem("Tools/XRFixIt/Split Battery & Heatsink Screws")]
        public static void RunSplitMenu()
        {
            string summary = RunSplit();
            Debug.Log(summary);
        }

        public static string RunSplit()
        {
            if (!AssetDatabase.IsValidFolder(OutputDir))
            {
                AssetDatabase.CreateFolder(ParentArtDir, OutputFolderName);
            }

            var log = new System.Text.StringBuilder();
            GameObject prefabRoot = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                var manager = prefabRoot.GetComponent<LaptopDisassemblyManager>();
                if (manager == null)
                {
                    return "ERROR: LaptopDisassemblyManager not found on prefab root.";
                }

                var oldBatteryScrews = prefabRoot.GetComponentsInChildren<LaptopDisassemblyPart>(true)
                    .FirstOrDefault(p => p.name == "Battery_Screws");
                var oldThermalScrews = prefabRoot.GetComponentsInChildren<LaptopDisassemblyPart>(true)
                    .FirstOrDefault(p => p.name == "Thermal_Screws");

                var newBatteryParts = SplitScrewGroupInPrefab(
                    prefabRoot, manager, "Battery_Screws", "Battery_Screw", "Sekrup Baterai", 4, log);
                var newThermalParts = SplitScrewGroupInPrefab(
                    prefabRoot, manager, "Thermal_Screws", "Thermal_Screw", "Sekrup Heatsink", 5, log);

                if (newBatteryParts.Count != 4 || newThermalParts.Count != 5)
                {
                    return "ERROR: Unexpected split counts.\n" + log;
                }

                ReplacePrerequisite(prefabRoot, "Battery_Pack", oldBatteryScrews, newBatteryParts, log);
                ReplacePrerequisite(prefabRoot, "Thermal_Module_Main", oldThermalScrews, newThermalParts, log);

                var mgrSo = new SerializedObject(manager);
                var partsProp = mgrSo.FindProperty("parts");
                var finalParts = new List<UnityEngine.Object>();
                for (int i = 0; i < partsProp.arraySize; i++)
                {
                    var p = partsProp.GetArrayElementAtIndex(i).objectReferenceValue as LaptopDisassemblyPart;
                    if (p == null || p == oldBatteryScrews || p == oldThermalScrews) continue;
                    if (!finalParts.Contains(p)) finalParts.Add(p);
                }
                foreach (var p in newBatteryParts) if (!finalParts.Contains(p)) finalParts.Add(p);
                foreach (var p in newThermalParts) if (!finalParts.Contains(p)) finalParts.Add(p);

                partsProp.ClearArray();
                for (int i = 0; i < finalParts.Count; i++)
                {
                    partsProp.InsertArrayElementAtIndex(i);
                    partsProp.GetArrayElementAtIndex(i).objectReferenceValue = finalParts[i];
                }
                mgrSo.ApplyModifiedPropertiesWithoutUndo();

                PrefabUtility.SaveAsPrefabAsset(prefabRoot, PrefabPath);
                AssetDatabase.SaveAssets();
                log.AppendLine($"SUCCESS: Saved '{PrefabPath}' with {finalParts.Count} total parts.");
                return log.ToString();
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(prefabRoot);
            }
        }

        private static List<ScrewCluster> ClusterMeshIntoScrews(Mesh mesh, float mergeDistance)
        {
            Vector3[] verts = mesh.vertices;
            int n = verts.Length;
            int[] parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }

            void Union(int a, int b)
            {
                a = Find(a);
                b = Find(b);
                if (a != b) parent[a] = b;
            }

            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                int[] tris = mesh.GetTriangles(s);
                for (int i = 0; i < tris.Length; i += 3)
                {
                    Union(tris[i], tris[i + 1]);
                    Union(tris[i + 1], tris[i + 2]);
                }
            }

            var islandVerts = new Dictionary<int, List<int>>();
            var islandBounds = new Dictionary<int, Bounds>();
            for (int i = 0; i < n; i++)
            {
                int r = Find(i);
                if (!islandVerts.TryGetValue(r, out var list))
                {
                    list = new List<int>();
                    islandVerts[r] = list;
                    islandBounds[r] = new Bounds(verts[i], Vector3.zero);
                }
                list.Add(i);
                Bounds b = islandBounds[r];
                b.Encapsulate(verts[i]);
                islandBounds[r] = b;
            }

            var roots = islandVerts.Keys.ToList();
            var merged = new bool[roots.Count];
            var clusters = new List<ScrewCluster>();
            float mergeDistSq = mergeDistance * mergeDistance;

            for (int i = 0; i < roots.Count; i++)
            {
                if (merged[i]) continue;
                merged[i] = true;
                var cluster = new ScrewCluster();
                var queue = new Queue<int>();
                queue.Enqueue(i);
                bool hasBounds = false;

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int curRoot = roots[cur];
                    cluster.VertexIndices.AddRange(islandVerts[curRoot]);
                    Bounds curB = islandBounds[curRoot];
                    if (!hasBounds)
                    {
                        cluster.LocalBounds = curB;
                        hasBounds = true;
                    }
                    else
                    {
                        cluster.LocalBounds.Encapsulate(curB);
                    }

                    for (int j = 0; j < roots.Count; j++)
                    {
                        if (merged[j]) continue;
                        Bounds otherB = islandBounds[roots[j]];
                        if ((curB.center - otherB.center).sqrMagnitude <= mergeDistSq)
                        {
                            merged[j] = true;
                            queue.Enqueue(j);
                        }
                    }
                }

                cluster.LocalCenter = cluster.LocalBounds.center;
                clusters.Add(cluster);
            }

            clusters.Sort((a, b) =>
            {
                int cmpX = a.LocalCenter.x.CompareTo(b.LocalCenter.x);
                return Mathf.Abs(a.LocalCenter.x - b.LocalCenter.x) > 0.01f
                    ? cmpX
                    : a.LocalCenter.y.CompareTo(b.LocalCenter.y);
            });
            return clusters;
        }

        private static Mesh BuildRecenteredSubMesh(Mesh src, ScrewCluster cluster, string meshName)
        {
            var vertSet = new HashSet<int>(cluster.VertexIndices);
            var oldToNew = new Dictionary<int, int>(cluster.VertexIndices.Count);

            Vector3[] srcVerts = src.vertices;
            Vector3[] srcNormals = src.normals;
            Vector4[] srcTangents = src.tangents;
            Vector2[] srcUv = src.uv;
            bool hasNormals = srcNormals != null && srcNormals.Length == srcVerts.Length;
            bool hasTangents = srcTangents != null && srcTangents.Length == srcVerts.Length;
            bool hasUv = srcUv != null && srcUv.Length == srcVerts.Length;

            var newVerts = new List<Vector3>(cluster.VertexIndices.Count);
            var newNormals = new List<Vector3>(cluster.VertexIndices.Count);
            var newTangents = new List<Vector4>(cluster.VertexIndices.Count);
            var newUv = new List<Vector2>(cluster.VertexIndices.Count);

            foreach (int oldIdx in cluster.VertexIndices)
            {
                oldToNew[oldIdx] = newVerts.Count;
                newVerts.Add(srcVerts[oldIdx] - cluster.LocalCenter);
                if (hasNormals) newNormals.Add(srcNormals[oldIdx]);
                if (hasTangents) newTangents.Add(srcTangents[oldIdx]);
                if (hasUv) newUv.Add(srcUv[oldIdx]);
            }

            var subMeshTris = new List<int[]>();
            for (int s = 0; s < src.subMeshCount; s++)
            {
                int[] srcTris = src.GetTriangles(s);
                var kept = new List<int>();
                for (int i = 0; i < srcTris.Length; i += 3)
                {
                    if (vertSet.Contains(srcTris[i]) && vertSet.Contains(srcTris[i + 1]) && vertSet.Contains(srcTris[i + 2]))
                    {
                        kept.Add(oldToNew[srcTris[i]]);
                        kept.Add(oldToNew[srcTris[i + 1]]);
                        kept.Add(oldToNew[srcTris[i + 2]]);
                    }
                }
                subMeshTris.Add(kept.ToArray());
            }

            var dst = new Mesh { name = meshName };
            dst.SetVertices(newVerts);
            if (hasNormals) dst.SetNormals(newNormals);
            if (hasTangents) dst.SetTangents(newTangents);
            if (hasUv) dst.SetUVs(0, newUv);
            dst.subMeshCount = subMeshTris.Count;
            for (int s = 0; s < subMeshTris.Count; s++)
            {
                dst.SetTriangles(subMeshTris[s], s);
            }
            if (!hasNormals) dst.RecalculateNormals();
            dst.RecalculateBounds();
            return dst;
        }

        private static List<LaptopDisassemblyPart> SplitScrewGroupInPrefab(
            GameObject prefabRoot,
            LaptopDisassemblyManager manager,
            string sourceGoName,
            string newNamePrefix,
            string displayNamePrefix,
            int expectedCount,
            System.Text.StringBuilder log)
        {
            var createdParts = new List<LaptopDisassemblyPart>();
            Transform srcTransform = prefabRoot.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == sourceGoName);
            if (srcTransform == null)
            {
                log.AppendLine($"ERROR: '{sourceGoName}' not found.");
                return createdParts;
            }

            var srcPart = srcTransform.GetComponent<LaptopDisassemblyPart>();
            var srcFilter = srcTransform.GetComponent<MeshFilter>();
            var srcRenderer = srcTransform.GetComponent<MeshRenderer>();
            if (srcPart == null || srcFilter == null || srcFilter.sharedMesh == null || srcRenderer == null)
            {
                log.AppendLine($"ERROR: Missing components on '{sourceGoName}'.");
                return createdParts;
            }

            var clusters = ClusterMeshIntoScrews(srcFilter.sharedMesh, mergeDistance: 0.015f);
            log.AppendLine($"Clustered '{sourceGoName}' => {clusters.Count} screws (expected {expectedCount}).");
            if (clusters.Count != expectedCount) return createdParts;

            Transform parent = srcTransform.parent;
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                Transform ch = parent.GetChild(i);
                if (ch.name.StartsWith(newNamePrefix + "_"))
                {
                    Object.DestroyImmediate(ch.gameObject);
                }
            }

            var srcSo = new SerializedObject(srcPart);
            var srcReqsProp = srcSo.FindProperty("removePrerequisites");
            var copiedPrereqs = new List<Object>();
            for (int i = 0; i < srcReqsProp.arraySize; i++)
            {
                copiedPrereqs.Add(srcReqsProp.GetArrayElementAtIndex(i).objectReferenceValue);
            }

            for (int i = 0; i < clusters.Count; i++)
            {
                string idxStr = (i + 1).ToString("00");
                string partGoName = $"{newNamePrefix}_{idxStr}";
                string assetPath = $"{OutputDir}/{partGoName}.asset";

                Mesh splitMesh = BuildRecenteredSubMesh(srcFilter.sharedMesh, clusters[i], partGoName);
                Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
                if (existing != null)
                {
                    EditorUtility.CopySerialized(splitMesh, existing);
                    Object.DestroyImmediate(splitMesh);
                }
                else
                {
                    AssetDatabase.CreateAsset(splitMesh, assetPath);
                }
                Mesh savedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);

                GameObject screwGo = new GameObject(partGoName);
                screwGo.layer = srcTransform.gameObject.layer;
                screwGo.transform.SetParent(parent, false);

                Vector3 worldPos = srcTransform.TransformPoint(clusters[i].LocalCenter);
                screwGo.transform.localPosition = parent.InverseTransformPoint(worldPos);
                screwGo.transform.localRotation = srcTransform.localRotation;
                screwGo.transform.localScale = srcTransform.localScale;

                var mf = screwGo.AddComponent<MeshFilter>();
                mf.sharedMesh = savedMesh;

                var mr = screwGo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = srcRenderer.sharedMaterials;

                var box = screwGo.AddComponent<BoxCollider>();
                Vector3 meshSize = savedMesh.bounds.size;
                box.center = savedMesh.bounds.center;
                box.size = new Vector3(
                    Mathf.Max(0.014f, meshSize.x),
                    Mathf.Max(0.014f, meshSize.y),
                    Mathf.Max(0.018f, meshSize.z));

                var simple = screwGo.AddComponent<XRSimpleInteractable>();
                var simpleSo = new SerializedObject(simple);
                var colList = simpleSo.FindProperty("m_Colliders");
                colList.ClearArray();
                colList.InsertArrayElementAtIndex(0);
                colList.GetArrayElementAtIndex(0).objectReferenceValue = box;
                simpleSo.ApplyModifiedPropertiesWithoutUndo();

                var part = screwGo.AddComponent<LaptopDisassemblyPart>();
                var partSo = new SerializedObject(part);
                partSo.FindProperty("displayName").stringValue = $"{displayNamePrefix} {idxStr}";
                partSo.FindProperty("requiresScrewdriver").boolValue = true;
                partSo.FindProperty("isScrew").boolValue = true;
                partSo.FindProperty("liftDistance").floatValue = 0.045f;
                partSo.FindProperty("animDuration").floatValue = 0.42f;
                partSo.FindProperty("trayScale").floatValue = 1f;
                partSo.FindProperty("manager").objectReferenceValue = manager;
                partSo.FindProperty("interactable").objectReferenceValue = simple;

                var rendsProp = partSo.FindProperty("partRenderers");
                rendsProp.ClearArray();
                rendsProp.InsertArrayElementAtIndex(0);
                rendsProp.GetArrayElementAtIndex(0).objectReferenceValue = mr;

                var reqsProp = partSo.FindProperty("removePrerequisites");
                reqsProp.ClearArray();
                for (int r = 0; r < copiedPrereqs.Count; r++)
                {
                    reqsProp.InsertArrayElementAtIndex(r);
                    reqsProp.GetArrayElementAtIndex(r).objectReferenceValue = copiedPrereqs[r];
                }
                partSo.ApplyModifiedPropertiesWithoutUndo();

                createdParts.Add(part);
                log.AppendLine($"  + {partGoName} ('{displayNamePrefix} {idxStr}') localPos={screwGo.transform.localPosition:F4} verts={savedMesh.vertexCount}");
            }

            srcTransform.gameObject.SetActive(false);
            return createdParts;
        }

        private static void ReplacePrerequisite(
            GameObject prefabRoot,
            string targetPartGoName,
            LaptopDisassemblyPart oldReq,
            List<LaptopDisassemblyPart> newReqs,
            System.Text.StringBuilder log)
        {
            Transform t = prefabRoot.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(x => x.name == targetPartGoName);
            if (t == null) return;
            var part = t.GetComponent<LaptopDisassemblyPart>();
            if (part == null) return;

            var so = new SerializedObject(part);
            var reqsProp = so.FindProperty("removePrerequisites");
            var updated = new List<Object>();
            for (int i = 0; i < reqsProp.arraySize; i++)
            {
                var obj = reqsProp.GetArrayElementAtIndex(i).objectReferenceValue;
                if (obj == null || obj == oldReq) continue;
                if (!updated.Contains(obj)) updated.Add(obj);
            }
            foreach (var nr in newReqs)
            {
                if (nr != null && !updated.Contains(nr)) updated.Add(nr);
            }

            reqsProp.ClearArray();
            for (int i = 0; i < updated.Count; i++)
            {
                reqsProp.InsertArrayElementAtIndex(i);
                reqsProp.GetArrayElementAtIndex(i).objectReferenceValue = updated[i];
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            log.AppendLine($"Updated prerequisites on '{targetPartGoName}' => {updated.Count} entries.");
        }
    }
}
