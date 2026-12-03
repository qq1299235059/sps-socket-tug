using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
using VRC.Dynamics;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 路径 C 集成自检：构造一个带骨骼的合成 Avatar，强制使用 ProceduralBonePhysBone 后端，
    /// 真实跑一遍 NDMF，断言：骨骼链生成、蒙皮权重剥离、VRCPhysBone 挂载、组件被销毁。
    /// </summary>
    internal static class SpsTugPathCTest
    {
        private const string AvatarName = "__SpsTug_PathC_Avatar";
        private const string ReportPrefix = "[SPS Socket Tug][PathCTest]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Path C Bone Test", priority = 202)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug", ok ? "路径 C 自检通过，详见 Console。" : "路径 C 自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Path C test failed:\n" + report);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject root = null;
            Texture2D mask = null;

            try
            {
                root = new GameObject(AvatarName);
                root.AddComponent<VRCAvatarDescriptor>();

                var hips = new GameObject("Hips").transform;
                hips.SetParent(root.transform, false);
                var chest = new GameObject("Chest").transform;
                chest.SetParent(hips, false);
                chest.localPosition = new Vector3(0f, 0.05f, 0f);

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();

                var mesh = BuildGridMesh(20, 0.05f);
                var weights = new BoneWeight[mesh.vertexCount];
                for (var i = 0; i < weights.Length; i++)
                {
                    // 上半部分绑 Chest，下半部分绑 Hips，保证"主导父骨骼投票"有明确赢家
                    var y = mesh.vertices[i].y;
                    var chestWeight = Mathf.Clamp01((y + 0.05f) / 0.1f);
                    weights[i] = new BoneWeight
                    {
                        boneIndex0 = 0,
                        weight0 = 1f - chestWeight,
                        boneIndex1 = 1,
                        weight1 = chestWeight,
                        boneIndex2 = 0,
                        weight2 = 0f,
                        boneIndex3 = 0,
                        weight3 = 0f
                    };
                }

                mesh.boneWeights = weights;
                mesh.bindposes = new[]
                {
                    hips.worldToLocalMatrix * smr.transform.localToWorldMatrix,
                    chest.worldToLocalMatrix * smr.transform.localToWorldMatrix
                };
                smr.bones = new[] { hips, chest };
                smr.rootBone = hips;
                smr.sharedMesh = mesh;
                smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) };
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                mask = CreateRadialMask(64);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.ProceduralBonePhysBone;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.overrideSocketAxis = true;
                tug.geometry.localOriginOffset = Vector3.zero;
                tug.geometry.localOutwardAxis = Vector3.forward;
                tug.tessellation.buildTimeSubdivLevels = 0;
                tug.physBone.enableFourWayContactTilt = true;
                tug.physBone.maxTiltAngle = 22f;

                AvatarProcessor.ProcessAvatar(root);

                var deform = smr.bones.FirstOrDefault(b => b != null && b.name.StartsWith(SpsTugConstants.BoneDeformPrefix));
                if (deform == null)
                {
                    failures.Add("没有生成 " + SpsTugConstants.BoneDeformPrefix + "* 形变骨骼");
                }
                else
                {
                    sb.AppendLine("deformBone=" + deform.name + " parent=" + deform.parent.name);
                    var physBone = deform.GetComponent<VRCPhysBone>();
                    if (physBone == null) failures.Add("形变骨骼上没有 VRCPhysBone");
                    else
                    {
                        sb.AppendLine($"physBone spring={physBone.spring:F2} pull={physBone.pull:F2} immobile={physBone.immobile:F2}");
                        if (physBone.allowGrabbing != VRCPhysBoneBase.AdvancedBool.False)
                            failures.Add("VRCPhysBone 的 allowGrabbing 未被关闭（别人会抓坏网格）");
                        if (physBone.allowPosing != VRCPhysBoneBase.AdvancedBool.False)
                            failures.Add("VRCPhysBone 的 allowPosing 未被关闭");
                        if (physBone.integrationType != VRCPhysBoneBase.IntegrationType.Advanced)
                            failures.Add("VRCPhysBone 未使用 Advanced 积分");
                        if (physBone.immobileType != VRCPhysBoneBase.ImmobileType.World)
                            failures.Add("VRCPhysBone 的 Immobile 不是 World 模式");
                    }

                    var driver = deform.parent;
                    if (driver == null || !driver.name.StartsWith(SpsTugConstants.BoneDriverPrefix))
                        failures.Add("形变骨骼的父节点不是 " + SpsTugConstants.BoneDriverPrefix + "*");
                    else
                    {
                        var anchor = driver.parent;
                        if (anchor == null || !anchor.name.StartsWith(SpsTugConstants.BoneAnchorPrefix))
                            failures.Add("Driver 的父节点不是 " + SpsTugConstants.BoneAnchorPrefix + "*");
                    }

                    sb.AppendLine("bones=" + smr.bones.Length + " (原 2 + 新增 " + (smr.bones.Length - 2) + ")");
                    if (smr.bones.Length != 3) failures.Add($"SMR 骨骼数应为 3，实际 {smr.bones.Length}");

                    var meshWeights = smr.sharedMesh.GetAllBoneWeights();
                    var newBoneIndex = Array.IndexOf(smr.bones, deform);
                    var weighted = 0;
                    foreach (var w in meshWeights) if (w.boneIndex == newBoneIndex && w.weight > 0.001f) weighted++;
                    sb.AppendLine("vertsWeightedToNewBone=" + weighted);
                    if (weighted == 0) failures.Add("没有任何顶点被重新蒙皮到新骨骼（权重剥离失败）");

                    var sumBad = 0;
                    var bonesPerVertex = smr.sharedMesh.GetBonesPerVertex();
                    var cursor = 0;
                    for (var i = 0; i < bonesPerVertex.Length; i++)
                    {
                        var count = bonesPerVertex[i];
                        var sum = 0f;
                        for (var k = 0; k < count; k++) sum += meshWeights[cursor + k].weight;
                        cursor += count;
                        if (Mathf.Abs(sum - 1f) > 0.01f) sumBad++;
                    }

                    sb.AppendLine("vertsWithBadWeightSum=" + sumBad);
                    if (sumBad > 0) failures.Add($"{sumBad} 个顶点的蒙皮权重和不为 1");
                }

                var leftovers = root.GetComponentsInChildren<Vrc.SpsSocketTug.SpsSocketTugComponent>(true);
                if (leftovers.Length != 0) failures.Add("IEditorOnly 组件残留：" + leftovers.Length);

                // ---- 四向 Contact 与倾斜层 ----
                var contacts = root.GetComponentsInChildren<Transform>(true)
                    .Count(t => t.name.StartsWith("__SpsTug_Contact_", StringComparison.Ordinal));
                sb.AppendLine("contactReceivers=" + contacts);
                if (contacts != 4) failures.Add($"四向 Contact 接收器数量应为 4，实际 {contacts}");

                var controller = Resources.FindObjectsOfTypeAll<UnityEditor.Animations.AnimatorController>()
                    .Where(c => c != null && c.name.StartsWith("SPS_Tug_") && c.name.Contains("PathC_Avatar"))
                    .OrderByDescending(c => c.GetInstanceID())
                    .FirstOrDefault();
                if (controller == null)
                {
                    failures.Add("未找到路径 C 生成的 AnimatorController");
                }
                else
                {
                    var layerNames = controller.layers.Select(l => l.name).ToArray();
                    sb.AppendLine("layers=" + string.Join(",", layerNames));
                    if (!layerNames.Contains("Tug/TiltPitch")) failures.Add("缺少 Tug/TiltPitch 倾斜层");
                    if (!layerNames.Contains("Tug/TiltYaw")) failures.Add("缺少 Tug/TiltYaw 倾斜层");

                    var tiltParams = controller.parameters.Select(p => p.name)
                        .Where(n => n.StartsWith("SPS_Tug_Prox", StringComparison.Ordinal)).ToArray();
                    sb.AppendLine("tiltParams=" + string.Join(",", tiltParams));
                    if (tiltParams.Length < 4) failures.Add("四个 Proximity 参数未全部注册进控制器");

                    var pitchLayer = controller.layers.FirstOrDefault(l => l.name == "Tug/TiltPitch");
                    var pitchTree = pitchLayer?.stateMachine?.states.Select(s => s.state).FirstOrDefault()?.motion
                        as UnityEditor.Animations.BlendTree;
                    if (pitchTree == null)
                    {
                        failures.Add("Tug/TiltPitch 层不是 BlendTree");
                    }
                    else
                    {
                        sb.AppendLine($"pitchTree type={pitchTree.blendType} children={pitchTree.children.Length}");
                        if (pitchTree.blendType != UnityEditor.Animations.BlendTreeType.FreeformCartesian2D)
                            failures.Add("倾斜层不是 2D Freeform Cartesian");
                        if (pitchTree.children.Length != 4) failures.Add("倾斜层应有 4 个角点");

                        var cornerClip = pitchTree.children[1].motion as AnimationClip;
                        var curve = cornerClip == null ? null : AnimationUtility.GetEditorCurve(cornerClip,
                            UnityEditor.EditorCurveBinding.FloatCurve(string.Empty, typeof(Transform), "m_LocalEulerAngles.x"));
                        if (curve == null) failures.Add("倾斜角点没有写 m_LocalEulerAngles.x 曲线");
                        else
                        {
                            sb.AppendLine("pitchMaxDeg=" + curve.keys[0].value.ToString("F1"));
                            if (Mathf.Abs(curve.keys[0].value - 22f) > 0.5f)
                                failures.Add($"倾斜角应为 maxTiltAngle=22°，实际 {curve.keys[0].value}");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                failures.Add("异常：" + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                if (mask != null) UnityEngine.Object.DestroyImmediate(mask);
            }

            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            report = sb.ToString();
            return failures.Count == 0;
        }

        private static Mesh BuildGridMesh(int n, float half)
        {
            var vertices = new Vector3[(n + 1) * (n + 1)];
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector4[vertices.Length];
            var uvs = new Vector2[vertices.Length];

            for (var y = 0; y <= n; y++)
            {
                for (var x = 0; x <= n; x++)
                {
                    var i = y * (n + 1) + x;
                    var u = (float)x / n;
                    var v = (float)y / n;
                    vertices[i] = new Vector3(Mathf.Lerp(-half, half, u), Mathf.Lerp(-half, half, v), 0f);
                    normals[i] = Vector3.forward;
                    tangents[i] = new Vector4(1f, 0f, 0f, -1f);
                    uvs[i] = new Vector2(u, v);
                }
            }

            var triangles = new List<int>();
            for (var y = 0; y < n; y++)
            {
                for (var x = 0; x < n; x++)
                {
                    var i0 = y * (n + 1) + x;
                    var i1 = i0 + 1;
                    var i2 = i0 + (n + 1);
                    var i3 = i2 + 1;
                    triangles.Add(i0); triangles.Add(i2); triangles.Add(i1);
                    triangles.Add(i1); triangles.Add(i2); triangles.Add(i3);
                }
            }

            var mesh = new Mesh { name = "PathCBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        /// <summary>GLSL 语义的 smoothstep(edge0, edge1, x)（注意 Unity 的 Mathf.SmoothStep 是插值语义，不能混用）。</summary>
        private static float SmoothStepRange(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
        private static Texture2D CreateRadialMask(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "PathCMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var w = Mathf.Clamp01(1f - SmoothStepRange(0.35f, 0.95f, r));
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
