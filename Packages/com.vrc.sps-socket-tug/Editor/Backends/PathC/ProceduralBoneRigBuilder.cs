using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEditor.Animations;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;
using ContactBase = VRC.Dynamics.ContactBase;
using ContactReceiverBase = VRC.Dynamics.ContactReceiver;
using VRCContactReceiver = VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver;
using VRCPhysBone = VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone;
using VRCPhysBoneBase = VRC.Dynamics.VRCPhysBoneBase;

namespace Vrc.SpsSocketTug.Editor.Backends.PathC
{
    /// <summary>
    /// 路径 C 程序化骨骼链的构建产物（供后端填写 Binding 与日志统计）。
    /// </summary>
    internal sealed class ProceduralBoneRig
    {
        /// <summary>__SpsTug_Anchor_{id}：Socket 原点与拔出方向的固定参考坐标系。</summary>
        public Transform Anchor;

        /// <summary>__SpsTug_Driver_{id}：由 FX 状态机驱动 localPosition.z 的骨骼。</summary>
        public Transform Driver;

        /// <summary>__SpsTug_DeformPB_{id}：挂载 VRCPhysBone、真正写入 renderer.bones 的变形骨骼。</summary>
        public Transform DeformPB;

        /// <summary>__SpsTug_DeformPB_End_{id}：PhysBone 的力臂末端。</summary>
        public Transform DeformEnd;

        /// <summary>骨骼链挂载到的父骨骼（Dominant Parent Bone）。</summary>
        public Transform ParentBone;

        /// <summary>新骨骼在 renderer.bones 中的索引。</summary>
        public int DeformBoneIndex = -1;

        /// <summary>投票选出的主导父骨骼索引（-1 表示未投票 / 无蒙皮数据）。</summary>
        public int DominantBoneIndex = -1;

        /// <summary>是否成功完成蒙皮权重剥离。</summary>
        public bool WeightsTransferred;

        /// <summary>被写入拉出权重的顶点数。</summary>
        public int WeightedVertexCount;

        /// <summary>生成的四向 Contact Receiver 数量（0~4）。</summary>
        public int ContactReceiverCount;
    }

    /// <summary>
    /// 路径 C 构建期骨骼装配器：
    ///  · 主导父骨骼投票（Dominant Parent Bone Voting）；
    ///  · 按 Socket 世界姿态生成 Anchor → Driver → DeformPB → End 四级链（局部 +Z 严格对齐拔出方向）；
    ///  · 扩充 renderer.bones / bindposes 并把原始蒙皮权重按遮罩非线性剥离给新骨骼；
    ///  · 配置 VRCPhysBone 弹簧参数（禁用抓取 / 摆拍）与四向 VRCContactReceiver 阵列。
    ///
    /// 所有改动只作用于克隆网格与新建物体，绝不触碰用户 FBX / 材质 / Animator 资产。
    /// </summary>
    internal static class ProceduralBoneRigBuilder
    {
        private const string LogPrefix = "[SPS Socket Tug]";

        /// <summary>PhysBone 末端力臂长度（局部单位，与网格局部单位一致）。</summary>
        public const float DeformTipLength = 0.035f;

        /// <summary>单顶点最大骨骼影响数（与 Unity 传统 BoneWeight 对齐）。</summary>
        private const int MaxInfluencesPerVertex = 4;

        /// <summary>低于此权重视为「不受遮罩影响」，保持原始权重不变。</summary>
        private const float WeightEpsilon = 1e-4f;

        /// <summary>主导父骨骼投票的遮罩阈值。</summary>
        private const float DominantVoteThreshold = 0.2f;

        /// <summary>四向 Contact 的碰撞标签（VRChat 手部 Sender 的标准标签）。</summary>
        private const string ContactTag = "Finger";

        /// <summary>
        /// 在目标 SkinnedMeshRenderer 上装配程序化骨骼链，并返回构建产物。
        /// 调用前 <see cref="SpsTugInstance.Mesh"/> 必须已经指向克隆网格（renderer.sharedMesh 同步更新）。
        /// </summary>
        public static ProceduralBoneRig Build(SpsTugInstance inst)
        {
            if (inst == null) throw new ArgumentNullException(nameof(inst));

            var renderer = inst.Renderer;
            if (renderer == null) throw new InvalidOperationException("路径 C：缺少目标 SkinnedMeshRenderer。");

            var mesh = inst.Mesh != null ? inst.Mesh : renderer.sharedMesh;
            if (mesh == null) throw new InvalidOperationException("路径 C：目标网格为空，无法构建程序化骨骼。");

            var socket = inst.Socket;
            if (socket == null) throw new InvalidOperationException("路径 C：Socket 几何尚未解算，无法定位骨骼链。");

            inst.Mesh = mesh;

            var rendererTransform = renderer.transform;
            var originWorld = rendererTransform.TransformPoint(socket.OriginLocal);
            var axisWorld = rendererTransform.TransformDirection(socket.OutwardAxisLocal);
            if (axisWorld.sqrMagnitude < 1e-10f) axisWorld = rendererTransform.forward;
            axisWorld.Normalize();

            var vertexCount = mesh.vertexCount;
            var uvs = ReadUvSafe(mesh);
            var mask = inst.Mask;

            // 关键：Unity 2022.3 的 mesh.GetBonesPerVertex() / GetAllBoneWeights() 返回的 NativeArray
            // 绑定在网格内部数据上，之后任何 mesh.bindposes / mesh.SetBoneWeights 等网格写入都会让句柄失效
            // （读取即抛 ObjectDisposedException: The UNKNOWN_OBJECT_TYPE has been deallocated）。
            // 因此这里立刻把蒙皮数据拷贝成托管数组并马上释放 NativeArray，之后再随意改网格。
            var skinReadable = TryReadSkinWeights(mesh, vertexCount, out var bonesPerVertex, out var allBoneWeights);
            if (vertexCount > 0 && !skinReadable)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：网格「{mesh.GetNameSafe()}」没有可读取的蒙皮权重" +
                                 "（未勾选 Read/Write Enabled，或没有任何骨骼权重）。将跳过权重剥离，只创建骨骼链与 PhysBone。");
            }

            var originalBones = renderer.bones;
            if (originalBones == null) originalBones = Array.Empty<Transform>();
            if (originalBones.Length == 0)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：目标渲染器没有任何骨骼（renderer.bones 为空），" +
                                 "将把骨骼链挂到 rootBone / 渲染器本身，并只写入新骨骼的权重。");
            }

            var dominantIndex = -1;
            if (skinReadable && mask != null && uvs != null && uvs.Length == vertexCount && originalBones.Length > 0)
            {
                dominantIndex = VoteDominantBone(mask, uvs, bonesPerVertex, allBoneWeights, originalBones);
            }

            var parentBone = ResolveParentBone(renderer, originalBones, dominantIndex);
            var rig = new ProceduralBoneRig
            {
                ParentBone = parentBone,
                DominantBoneIndex = dominantIndex
            };

            // ---- Anchor：Socket 原点，局部 +Z 对齐拔出方向 ----
            var anchorGo = new GameObject(SpsTugConstants.BoneAnchorPrefix + inst.Id);
            var anchor = anchorGo.transform;
            anchor.SetParent(parentBone, false);
            anchor.position = originWorld;
            anchor.rotation = BuildOutwardRotation(axisWorld, parentBone.rotation);
            anchor.localScale = ComputeChainScale(parentBone.lossyScale, rendererTransform.lossyScale);
            rig.Anchor = anchor;

            // ---- Driver：初始与 Anchor 重合，FX 只驱动它的 localPosition.z ----
            rig.Driver = CreateAlignedChild(SpsTugConstants.BoneDriverPrefix + inst.Id, anchor);

            // ---- DeformPB：挂 PhysBone、写入 SMR.bones 的变形骨骼 ----
            rig.DeformPB = CreateAlignedChild(SpsTugConstants.BoneDeformPrefix + inst.Id, rig.Driver);

            // ---- DeformPB_End：向后延长 0.035，提供弹簧摆动角度与惯性力臂 ----
            var endGo = new GameObject(SpsTugConstants.BoneDeformPrefix + "End_" + inst.Id);
            var end = endGo.transform;
            end.SetParent(rig.DeformPB, false);
            end.localPosition = new Vector3(0f, 0f, DeformTipLength);
            end.localRotation = Quaternion.identity;
            end.localScale = Vector3.one;
            rig.DeformEnd = end;

            // ---- 先挂 PhysBone：不依赖网格数据，保证即使后续蒙皮剥离失败，实验骨骼链也是完整可用的 ----
            ConfigurePhysBone(inst, rig.DeformPB.gameObject, rig.DeformPB);

            // ---- 绑定矩阵必须在骨骼链完成摆位之后计算（会改写 mesh.bindposes）----
            rig.DeformBoneIndex = ExtendRendererBones(renderer, mesh, rig.DeformPB);

            // ---- 蒙皮权重剥离（独立 try/catch，任何失败都只降级为「无权重」，不影响骨骼链 / PhysBone）----
            if (mask == null)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：遮罩为空，跳过蒙皮权重剥离（骨骼链与 PhysBone 仍会创建）。");
            }
            else if (vertexCount == 0)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：目标网格没有顶点，跳过蒙皮权重剥离。");
            }
            else if (uvs == null || uvs.Length != vertexCount)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：目标网格缺少 UV，无法采样遮罩，跳过蒙皮权重剥离。");
            }
            else if (!skinReadable)
            {
                // 原因已在上方统一提示，这里不再重复刷屏。
            }
            else
            {
                try
                {
                    var touched = 0;
                    rig.WeightsTransferred = TransferWeights(
                        inst, mesh, rig.DeformBoneIndex, uvs, bonesPerVertex, allBoneWeights, out touched);
                    rig.WeightedVertexCount = touched;
                }
                catch (Exception e)
                {
                    Debug.LogError($"{LogPrefix} 路径 C：蒙皮权重剥离失败（骨骼链与 PhysBone 已生效，网格保持原始权重）：{e}");
                    rig.WeightsTransferred = false;
                    rig.WeightedVertexCount = 0;
                }
            }

            // ---- 四向 Contact Receiver（可选）----
            rig.ContactReceiverCount = CreateContactReceivers(inst, rig.Anchor);

            return rig;
        }

        /// <summary>安全读取网格 UV（不可读网格会抛异常，这里降级为 null）。</summary>
        private static Vector2[] ReadUvSafe(Mesh mesh)
        {
            try
            {
                return mesh != null ? mesh.uv : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 读取蒙皮权重并**立刻拷贝为托管数组**，随后立即释放 Unity 返回的 NativeArray。
        /// 绝不能把该 NativeArray 跨过任何网格写入使用（mesh.bindposes / SetBoneWeights 会让其句柄失效）。
        /// </summary>
        private static bool TryReadSkinWeights(
            Mesh mesh,
            int vertexCount,
            out byte[] bonesPerVertex,
            out BoneWeight1[] allBoneWeights)
        {
            bonesPerVertex = null;
            allBoneWeights = null;
            if (mesh == null || vertexCount <= 0) return false;

            NativeArray<byte> rawPerVertex = default;
            NativeArray<BoneWeight1> rawWeights = default;
            try
            {
                rawPerVertex = mesh.GetBonesPerVertex();
                rawWeights = mesh.GetAllBoneWeights();
                if (!rawPerVertex.IsCreated || rawPerVertex.Length != vertexCount) return false;
                if (!rawWeights.IsCreated || rawWeights.Length == 0) return false;

                bonesPerVertex = new byte[rawPerVertex.Length];
                rawPerVertex.CopyTo(bonesPerVertex);
                allBoneWeights = new BoneWeight1[rawWeights.Length];
                rawWeights.CopyTo(allBoneWeights);

                return allBoneWeights.Length > 0;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：读取网格「{mesh.GetNameSafe()}」的蒙皮权重失败：" +
                                 $"{e.GetType().Name}: {e.Message}");
                bonesPerVertex = null;
                allBoneWeights = null;
                return false;
            }
            finally
            {
                SafeDispose(ref rawPerVertex);
                SafeDispose(ref rawWeights);
            }
        }

        /// <summary>释放 NativeArray，并吞掉「句柄已失效」这类无法避免的释放异常。</summary>
        private static void SafeDispose<T>(ref NativeArray<T> array) where T : struct
        {
            try
            {
                if (array.IsCreated) array.Dispose();
            }
            catch (Exception)
            {
                // 网格写入可能已经让句柄失效；释放失败不应中断构建。
            }

            array = default;
        }

        // ------------------------------------------------------------------
        // 1. 主导父骨骼投票
        // ------------------------------------------------------------------
        private static int VoteDominantBone(
            SpsTugMask mask,
            Vector2[] uvs,
            byte[] bonesPerVertex,
            BoneWeight1[] allBoneWeights,
            Transform[] bones)
        {
            var boneCount = bones.Length;
            var totals = new double[boneCount];
            var vertexCount = bonesPerVertex.Length;
            var totalWeightCount = allBoneWeights.Length;
            var offset = 0;

            for (var v = 0; v < vertexCount; v++)
            {
                var influenceCount = (int)bonesPerVertex[v];
                if (influenceCount > 0 && offset + influenceCount <= totalWeightCount)
                {
                    var uv = uvs[v];
                    var pull = mask.SamplePull(uv.x, uv.y);
                    if (pull > DominantVoteThreshold)
                    {
                        for (var k = 0; k < influenceCount; k++)
                        {
                            var boneWeight = allBoneWeights[offset + k];
                            var boneIndex = boneWeight.boneIndex;
                            if (boneIndex < 0 || boneIndex >= boneCount) continue;
                            if (IsGeneratedBone(bones[boneIndex])) continue;
                            totals[boneIndex] += boneWeight.weight * pull;
                        }
                    }
                }

                offset += influenceCount;
            }

            var bestIndex = -1;
            var bestTotal = 1e-6;
            for (var i = 0; i < totals.Length; i++)
            {
                if (totals[i] <= bestTotal) continue;
                bestTotal = totals[i];
                bestIndex = i;
            }

            return bestIndex;
        }

        /// <summary>
        /// 判断某根骨骼是否是本插件生成物（同一渲染器挂多个实例时，避免把上一个实例的
        /// DeformPB 误投成主导父骨骼，导致骨骼链被串到其他 Socket 的物理骨上）。
        /// </summary>
        private static bool IsGeneratedBone(Transform bone)
        {
            if (bone == null) return true;
            var name = bone.name;
            if (string.IsNullOrEmpty(name)) return false;
            return name.StartsWith(SpsTugConstants.BoneAnchorPrefix, StringComparison.Ordinal)
                   || name.StartsWith(SpsTugConstants.BoneDriverPrefix, StringComparison.Ordinal)
                   || name.StartsWith(SpsTugConstants.BoneDeformPrefix, StringComparison.Ordinal);
        }

        private static Transform ResolveParentBone(
            SkinnedMeshRenderer renderer,
            Transform[] bones,
            int dominantIndex)
        {
            if (dominantIndex >= 0 && dominantIndex < bones.Length && bones[dominantIndex] != null)
            {
                return bones[dominantIndex];
            }

            if (renderer.rootBone != null)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：无法通过权重投票确定主导父骨骼，" +
                                 $"已回退到 rootBone「{renderer.rootBone.name}」。");
                return renderer.rootBone;
            }

            for (var i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null) continue;
                Debug.LogWarning($"{LogPrefix} 路径 C：无法通过权重投票确定主导父骨骼，" +
                                 $"已回退到第一根骨骼「{bones[i].name}」。");
                return bones[i];
            }

            Debug.LogWarning($"{LogPrefix} 路径 C：渲染器没有任何骨骼可用，骨骼链将挂在渲染器物体「{renderer.name}」下。");
            return renderer.transform;
        }

        // ------------------------------------------------------------------
        // 2. 姿态与层级辅助
        // ------------------------------------------------------------------
        private static Transform CreateAlignedChild(string name, Transform parent)
        {
            var go = new GameObject(name);
            var tr = go.transform;
            tr.SetParent(parent, false);
            tr.localPosition = Vector3.zero;
            tr.localRotation = Quaternion.identity;
            tr.localScale = Vector3.one;
            return tr;
        }

        /// <summary>构造一个让局部 +Z 对齐世界拔出方向的旋转（自动挑选不共线的 up 参考轴）。</summary>
        private static Quaternion BuildOutwardRotation(Vector3 outwardWorld, Quaternion parentRotation)
        {
            var up = Vector3.ProjectOnPlane(parentRotation * Vector3.up, outwardWorld);
            if (up.sqrMagnitude < 1e-6f)
            {
                up = Vector3.ProjectOnPlane(Vector3.up, outwardWorld);
            }

            if (up.sqrMagnitude < 1e-6f)
            {
                up = Vector3.ProjectOnPlane(Vector3.right, outwardWorld);
            }

            if (up.sqrMagnitude < 1e-6f)
            {
                up = Vector3.ProjectOnPlane(Vector3.forward, outwardWorld);
            }

            return Quaternion.LookRotation(outwardWorld, up.normalized);
        }

        /// <summary>
        /// 让骨骼链的世界缩放等于渲染器世界缩放，保证 Driver 位移（网格局部单位）与网格变形量一一对应。
        /// </summary>
        private static Vector3 ComputeChainScale(Vector3 parentLossyScale, Vector3 rendererLossyScale)
        {
            return new Vector3(
                SafeScaleRatio(rendererLossyScale.x, parentLossyScale.x),
                SafeScaleRatio(rendererLossyScale.y, parentLossyScale.y),
                SafeScaleRatio(rendererLossyScale.z, parentLossyScale.z));
        }

        private static float SafeScaleRatio(float desired, float current)
        {
            var currentAbs = Mathf.Abs(current);
            if (currentAbs < 1e-6f) return 1f;
            var ratio = Mathf.Abs(desired) / currentAbs;
            if (float.IsNaN(ratio) || float.IsInfinity(ratio)) return 1f;
            return Mathf.Clamp(ratio, 0.01f, 100f);
        }

        // ------------------------------------------------------------------
        // 3. 骨骼数组 / 绑定矩阵扩充
        // ------------------------------------------------------------------
        /// <summary>
        /// 把 <paramref name="deformBone"/> 追加为最后一根骨骼，并按 Unity 蒙皮矩阵定义写入绑定矩阵：
        /// bindpose = bone.worldToLocalMatrix * renderer.localToWorldMatrix。
        /// </summary>
        private static int ExtendRendererBones(SkinnedMeshRenderer renderer, Mesh mesh, Transform deformBone)
        {
            var rendererTransform = renderer.transform;
            var oldBones = renderer.bones;
            if (oldBones == null) oldBones = Array.Empty<Transform>();

            var newBoneIndex = oldBones.Length;
            var newBones = new Transform[newBoneIndex + 1];
            Array.Copy(oldBones, newBones, newBoneIndex);
            newBones[newBoneIndex] = deformBone;

            var oldBindposes = ReadBindposesSafe(mesh);
            if (oldBindposes == null) oldBindposes = Array.Empty<Matrix4x4>();

            var newBindposes = new Matrix4x4[newBones.Length];
            for (var i = 0; i < newBoneIndex; i++)
            {
                if (i < oldBindposes.Length)
                {
                    newBindposes[i] = oldBindposes[i];
                    continue;
                }

                // 旧绑定矩阵缺失时按标准公式补算，避免索引错位导致网格炸开。
                newBindposes[i] = oldBones[i] != null
                    ? oldBones[i].worldToLocalMatrix * rendererTransform.localToWorldMatrix
                    : Matrix4x4.identity;
            }

            newBindposes[newBoneIndex] = deformBone.worldToLocalMatrix * rendererTransform.localToWorldMatrix;

            renderer.bones = newBones;
            mesh.bindposes = newBindposes;
            return newBoneIndex;
        }

        private static Matrix4x4[] ReadBindposesSafe(Mesh mesh)
        {
            if (mesh == null) return null;
            try
            {
                return mesh.bindposes;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------
        // 4. 蒙皮权重剥离
        // ------------------------------------------------------------------
        private static bool TransferWeights(
            SpsTugInstance inst,
            Mesh mesh,
            int newBoneIndex,
            Vector2[] uvs,
            byte[] bonesPerVertex,
            BoneWeight1[] allBoneWeights,
            out int touchedVertexCount)
        {
            touchedVertexCount = 0;

            var vertexCount = mesh.vertexCount;
            var sourceWeightCount = allBoneWeights.Length;
            var mask = inst.Mask;
            var falloffPower = Mathf.Clamp(inst.Geometry != null ? inst.Geometry.falloffPower : 1.65f, 0.4f, 4f);

            var outputPerVertex = new byte[vertexCount];
            var outputWeights = new BoneWeight1[vertexCount * MaxInfluencesPerVertex];
            var scratch = new BoneWeight1[MaxInfluencesPerVertex + 1];

            var writeIndex = 0;
            var sourceOffset = 0;

            for (var v = 0; v < vertexCount; v++)
            {
                var influenceCount = (int)bonesPerVertex[v];
                if (sourceOffset + influenceCount > sourceWeightCount)
                {
                    influenceCount = Mathf.Max(0, sourceWeightCount - sourceOffset);
                }

                var uv = uvs[v];
                var pull = mask.SamplePull(uv.x, uv.y);
                var stiffness = mask.SampleStiffness(uv.x, uv.y);
                var tugWeight = ComputeTugWeight(pull, stiffness, falloffPower);

                if (tugWeight <= WeightEpsilon)
                {
                    // 未受遮罩影响：原样保留（最多保留 4 个影响，与 Unity 传统蒙皮一致）。
                    var keep = Mathf.Min(influenceCount, MaxInfluencesPerVertex);
                    var keepSum = 0f;
                    for (var k = 0; k < keep; k++)
                    {
                        outputWeights[writeIndex + k] = allBoneWeights[sourceOffset + k];
                        keepSum += allBoneWeights[sourceOffset + k].weight;
                    }

                    // 若原始影响数超过 4 被截断，重新归一化避免蒙皮总权重不足导致网格塌陷。
                    if (keep < influenceCount && keepSum > 1e-8f)
                    {
                        var keepInverse = 1f / keepSum;
                        for (var k = 0; k < keep; k++)
                        {
                            var item = outputWeights[writeIndex + k];
                            item.weight *= keepInverse;
                            outputWeights[writeIndex + k] = item;
                        }
                    }

                    outputPerVertex[v] = (byte)keep;
                    writeIndex += keep;
                }
                else
                {
                    // 原有权重按 (1 - w) 等比缩放，再加入新骨骼项，排序取 4 项后归一化。
                    var count = 0;
                    var remaining = 1f - tugWeight;
                    for (var k = 0; k < influenceCount && count < MaxInfluencesPerVertex; k++)
                    {
                        var source = allBoneWeights[sourceOffset + k];
                        var scaled = source.weight * remaining;
                        if (scaled <= 1e-6f) continue;
                        scratch[count] = new BoneWeight1 { boneIndex = source.boneIndex, weight = scaled };
                        count++;
                    }

                    scratch[count] = new BoneWeight1 { boneIndex = newBoneIndex, weight = tugWeight };
                    count++;

                    SortDescending(scratch, count);
                    if (count > MaxInfluencesPerVertex) count = MaxInfluencesPerVertex;

                    var sum = 0f;
                    for (var k = 0; k < count; k++) sum += scratch[k].weight;
                    var inverse = sum > 1e-8f ? 1f / sum : 0f;

                    for (var k = 0; k < count; k++)
                    {
                        outputWeights[writeIndex + k] = new BoneWeight1
                        {
                            boneIndex = scratch[k].boneIndex,
                            weight = scratch[k].weight * inverse
                        };
                    }

                    outputPerVertex[v] = (byte)count;
                    writeIndex += count;
                    touchedVertexCount++;
                }

                sourceOffset += bonesPerVertex[v];
            }

            if (writeIndex <= 0)
            {
                Debug.LogWarning($"{LogPrefix} 路径 C：没有生成任何蒙皮权重，已保持网格原始权重。");
                return false;
            }

            var nativePerVertex = new NativeArray<byte>(outputPerVertex, Allocator.Temp);
            var nativeWeights = new NativeArray<BoneWeight1>(writeIndex, Allocator.Temp);
            try
            {
                NativeArray<BoneWeight1>.Copy(outputWeights, 0, nativeWeights, 0, writeIndex);
                mesh.SetBoneWeights(nativePerVertex, nativeWeights);
            }
            catch (Exception e)
            {
                Debug.LogError($"{LogPrefix} 路径 C：写回蒙皮权重失败：{e}");
                return false;
            }
            finally
            {
                // 这两个数组是我们自己分配的，网格写入不会让它们失效；仍然用 SafeDispose 兜底。
                SafeDispose(ref nativePerVertex);
                SafeDispose(ref nativeWeights);
            }

            return touchedVertexCount > 0;
        }

        /// <summary>
        /// 拉出权重曲线：w = pow(smoothstep01(pull), falloffPower * lerp(0.65, 2.2, stiffness))。
        /// 指数越高，权重越集中在洞口内圈，形成悬链线式平滑剥离。
        /// </summary>
        private static float ComputeTugWeight(float pull, float stiffness, float falloffPower)
        {
            var smooth = SmoothStep01(Mathf.Clamp01(pull));
            var exponent = Mathf.Clamp(
                falloffPower * Mathf.Lerp(0.65f, 2.2f, Mathf.Clamp01(stiffness)),
                0.05f,
                12f);
            return Mathf.Clamp01(Mathf.Pow(smooth, exponent));
        }

        private static float SmoothStep01(float value)
        {
            var t = Mathf.Clamp01(value);
            return t * t * (3f - 2f * t);
        }

        private static void SortDescending(BoneWeight1[] weights, int count)
        {
            for (var i = 1; i < count; i++)
            {
                var current = weights[i];
                var j = i - 1;
                while (j >= 0 && weights[j].weight < current.weight)
                {
                    weights[j + 1] = weights[j];
                    j--;
                }

                weights[j + 1] = current;
            }
        }

        // ------------------------------------------------------------------
        // 5. VRCPhysBone 配置
        // ------------------------------------------------------------------
        private static void ConfigurePhysBone(SpsTugInstance inst, GameObject host, Transform deformBone)
        {
            var settings = inst.PhysBoneSettings;
            var physBone = host.AddComponent<VRCPhysBone>();

            physBone.rootTransform = deformBone;
            physBone.integrationType = VRCPhysBoneBase.IntegrationType.Advanced;
            physBone.pull = settings.pull;
            physBone.spring = settings.spring;
            physBone.stiffness = settings.stiffness;
            physBone.immobileType = VRCPhysBoneBase.ImmobileType.World;
            physBone.immobile = settings.immobile;
            physBone.limitType = VRCPhysBoneBase.LimitType.Angle;
            physBone.maxAngleX = settings.maxTiltAngle;
            physBone.maxAngleZ = settings.maxTiltAngle;

            // SDK 3.10.6：抓取 / 摆拍权限已升级为 AdvancedBool + PermissionFilter 双段式，
            // 这里两段全部关闭，避免其他玩家在近距离互动时把孔洞网格抓飞。
            physBone.allowGrabbing = VRCPhysBoneBase.AdvancedBool.False;
            physBone.grabFilter = new VRCPhysBoneBase.PermissionFilter { allowSelf = false, allowOthers = false };
            physBone.allowPosing = VRCPhysBoneBase.AdvancedBool.False;
            physBone.poseFilter = new VRCPhysBoneBase.PermissionFilter { allowSelf = false, allowOthers = false };

            // 禁止参与任何碰撞，纯粹的弹簧惯性回弹，避免与身体其他 PhysBone 互相抖动。
            physBone.allowCollision = VRCPhysBoneBase.AdvancedBool.False;
            physBone.collisionFilter = new VRCPhysBoneBase.PermissionFilter { allowSelf = false, allowOthers = false };

            physBone.grabMovement = 0f;

            // 不占用任何同步参数（零网络开销）。
            physBone.parameter = string.Empty;
        }

        // ------------------------------------------------------------------
        // 6. 四向 Contact Receiver（可选的斜向拔出偏转数据源）
        // ------------------------------------------------------------------
        private static int CreateContactReceivers(SpsTugInstance inst, Transform anchor)
        {
            var settings = inst.PhysBoneSettings;
            if (!settings.enableFourWayContactTilt) return 0;

            var geo = inst.Geometry;
            var referenceRadius = geo != null ? geo.referencePlugRadius : 0f;
            if (referenceRadius <= 1e-4f)
            {
                referenceRadius = inst.Socket != null
                    ? inst.Socket.ReferenceRadiusLocal
                    : 0.012f;
            }

            referenceRadius = Mathf.Max(0.002f, referenceRadius);
            var offset = referenceRadius * 1.35f;
            var radius = referenceRadius * 1.2f;

            var directionNames = new[] { "Up", "Down", "Left", "Right" };
            var directionVectors = new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right };

            var created = 0;
            for (var i = 0; i < directionNames.Length && created < 4; i++)
            {
                var go = new GameObject("__SpsTug_Contact_" + directionNames[i] + "_" + inst.Id);
                var tr = go.transform;
                tr.SetParent(anchor, false);
                tr.localPosition = directionVectors[i] * offset + new Vector3(0f, 0f, 0.015f);
                tr.localRotation = Quaternion.identity;
                tr.localScale = Vector3.one;

                var receiver = go.AddComponent<VRCContactReceiver>();
                receiver.rootTransform = tr;
                receiver.shapeType = ContactBase.ShapeType.Sphere;
                receiver.radius = radius;
                receiver.receiverType = ContactReceiverBase.ReceiverType.Proximity;
                receiver.collisionTags = new List<string> { ContactTag };

                // Local Only：不在网络上同步，各客户端本地独立运算，零同步位开销。
                receiver.localOnly = true;

                var parameterName = "SPS_Tug_Prox" + directionNames[i] + "_" + inst.Id;
                receiver.parameter = parameterName;
                EnsureControllerParameter(inst, parameterName);

                created++;
            }

            if (created > 0)
            {
                Debug.Log($"{LogPrefix} 路径 C：已在 Anchor 外圈生成 {created} 个 Local-Only Contact Receiver" +
                          "（参数已注册进 FX 控制器；斜向偏角动画层需由动画生成器消费这些接近度参数）。");
            }

            return created;
        }

        /// <summary>把 Contact 参数注册进 FX 控制器，避免 VRChat 构建期因参数缺失而报错。</summary>
        private static void EnsureControllerParameter(SpsTugInstance inst, string parameterName)
        {
            var controller = inst.Controller != null ? inst.Controller.Controller : null;
            if (controller == null || string.IsNullOrEmpty(parameterName)) return;

            var existing = controller.parameters;
            if (existing != null)
            {
                for (var i = 0; i < existing.Length; i++)
                {
                    if (existing[i] != null && existing[i].name == parameterName) return;
                }
            }

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = parameterName,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = 0f
            });
        }
    }

    /// <summary>Mesh.name 的安全访问扩展（避免运行时被销毁的网格抛出异常）。</summary>
    internal static class MeshNameExtensions
    {
        public static string GetNameSafe(this Mesh mesh)
        {
            return mesh != null ? mesh.name : "(null)";
        }
    }
}
