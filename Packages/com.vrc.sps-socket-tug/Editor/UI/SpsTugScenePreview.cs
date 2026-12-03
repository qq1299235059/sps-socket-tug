using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Backends.PathA;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// 非破坏性 Scene 视图实时预览：
    /// 1) 使用与构建期完全一致的 <see cref="SpsTugDeformationMath.Evaluate"/> 数学公式、
    ///    自动极性判定与 Submesh 过滤，实现所见即所得的拉出变形线框；
    /// 2) 开启「预览细分结果」后，按当前后端的细分设置（Path B 预细分阶数 / Path A GPU 细分倍率与 Phong 平滑）
    ///    在纯内存中对受影响局部区域执行红绿共形细分，并实时渲染细分+拉伸后的真实网格线框；
    /// 3) 绘制 3D 轴向深度标尺（锁存 / 预包裹 / 起拉 / 极限）。
    /// 绝不修改用户的任何原始网格或资产。
    /// </summary>
    internal sealed class SpsTugScenePreview : IDisposable
    {
        private const int MaxHeatSegments = 12000;
        private const int MaxPreviewSegments = 16000;
        private const int MaxSubdivPreviewTriangles = 16000;
        private const int MaxSubdivPreviewEdges = 20000;
        private const float TessActiveThreshold = 0.01f;

        private readonly SpsSocketTugComponent _component;

        private SpsTugSocketInfo _socket;
        private SpsTugMask _mask;
        private int _signature = int.MinValue;
        private int _evalSignature = int.MinValue;
        private float _lastEvaluatedStretch = -1f;

        private sealed class PreviewExtraShape
        {
            public SpsTugExtraBlendShape Entry;
            public Vector3[] VertexDeltas;
            public Vector3[] SubdivDeltas;
        }

        private Vector3[] _localVertices;
        private Vector3[] _localNormals;
        private Vector2[] _uvs;
        private readonly List<PreviewExtraShape> _extraShapes = new List<PreviewExtraShape>();
        private bool[] _vertexHasExtraDelta;
        private bool _hasExtraDeltas;
        private Vector3[] _worldPositions;
        private Vector3[] _deformedWorldPositions;
        private Matrix4x4[] _vertexSkinMatrices;
        private Matrix4x4 _smrLocalToWorld = Matrix4x4.identity;
        private bool _hasSkinning;

        private float[] _pull;
        private float[] _pinch;
        private float[] _tess;
        private float[] _stiffness;

        private Vector3[] _heatSegments;
        private Color[] _heatColors;
        private int[] _previewEdges;
        private int[] _affectedVertexIndices;

        // 局部细分预览缓存（纯内存）
        private Vector3[] _subdivLocalVertices;
        private Vector3[] _subdivWorldPositions;
        private Vector3[] _subdivDeformedWorldPositions;
        private Matrix4x4[] _subdivSkinMatrices;
        private float[] _subdivPull;
        private float[] _subdivPinch;
        private float[] _subdivStiffness;
        private int[] _subdivEdges;
        private bool[] _subdivEdgeIsNew;

        private Vector3 _worldOrigin;
        private Vector3 _worldAxis = Vector3.forward;
        private float _worldScale = 1f;
        private float _entryRadiusWorld = 0.012f;

        private GUIStyle _labelStyle;
        private GUIStyle _tickLabelStyle;

        private GUIStyle LabelStyle
        {
            get
            {
                if (_labelStyle != null) return _labelStyle;
                try
                {
                    var baseStyle = EditorStyles.miniBoldLabel;
                    if (baseStyle == null) return null;
                    _labelStyle = new GUIStyle(baseStyle)
                    {
                        normal = { textColor = new Color(1f, 0.88f, 0.4f) }
                    };
                }
                catch (Exception)
                {
                    _labelStyle = null;
                }
                return _labelStyle;
            }
        }

        private GUIStyle TickLabelStyle
        {
            get
            {
                if (_tickLabelStyle != null) return _tickLabelStyle;
                try
                {
                    var baseStyle = EditorStyles.miniLabel;
                    if (baseStyle == null) return null;
                    _tickLabelStyle = new GUIStyle(baseStyle)
                    {
                        fontSize = 10,
                        fontStyle = FontStyle.Bold,
                        normal = { textColor = new Color(0.92f, 0.96f, 1f) }
                    };
                }
                catch (Exception)
                {
                    _tickLabelStyle = null;
                }
                return _tickLabelStyle;
            }
        }

        /// <summary>0~1 的预览拉伸比例。</summary>
        public float Stretch = 0.65f;

        public bool ShowHeatmap = true;
        public bool ShowDeformation = true;
        public bool ShowAxisMarkers = true;

        /// <summary>开启后按当前细分设置真正细分受影响网格，并在 Scene 中绘制细分后的拉伸线框。</summary>
        public bool ShowSubdividedMesh = false;

        /// <summary>状态说明（为空代表一切正常）。</summary>
        public string StatusMessage = string.Empty;

        /// <summary>细分预览摘要信息（供 Inspector 预览卡片展示）。</summary>
        public string SubdivPreviewSummary { get; private set; } = string.Empty;

        public int AffectedVertexCount => _affectedVertexIndices != null ? _affectedVertexIndices.Length : 0;
        public int OriginalActiveTriangles { get; private set; }
        public int SubdividedActiveTriangles { get; private set; }
        public int PreviewSubdivLevels { get; private set; }
        public int ActiveSubmeshIndex { get; private set; }
        public bool HasSocket => _socket != null;

        public SpsTugScenePreview(SpsSocketTugComponent component)
        {
            _component = component;
            SceneView.duringSceneGui += OnSceneGui;
        }

        public void Dispose()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            Clear();
        }

        public void Invalidate()
        {
            _signature = int.MinValue;
            _evalSignature = int.MinValue;
            _lastEvaluatedStretch = -1f;
        }

        /// <summary>仅重算形变顶点位置（零网格/蒙皮/形态键缓存重建），供滑杆连续拖动时 60fps 流畅更新。</summary>
        public void ReevaluateDeformationOnly()
        {
            _evalSignature = int.MinValue;
            _lastEvaluatedStretch = -1f;
            if (_component == null || _socket == null || _worldPositions == null || _worldPositions.Length == 0) return;
            var clampedStretch = Mathf.Clamp01(Stretch);
            EvaluateDeformedPositions(clampedStretch);
            _lastEvaluatedStretch = clampedStretch;
            _evalSignature = ComputeEvalSignature();
        }

        private bool EnsureFresh()
        {
            if (_component == null) return false;

            int signature;
            try
            {
                signature = ComputeSignature();
            }
            catch (Exception)
            {
                return false;
            }

            if (signature != _signature || _worldPositions == null)
            {
                _signature = signature;
                _evalSignature = int.MinValue;
                Rebuild();
            }

            if (_worldPositions == null || _worldPositions.Length == 0) return false;

            var clampedStretch = Mathf.Clamp01(Stretch);
            var evalSig = ComputeEvalSignature();
            if (evalSig != _evalSignature || Mathf.Abs(clampedStretch - _lastEvaluatedStretch) > 0.0005f)
            {
                EvaluateDeformedPositions(clampedStretch);
                _lastEvaluatedStretch = clampedStretch;
                _evalSignature = evalSig;
            }

            return true;
        }

        private int ComputeEvalSignature()
        {
            unchecked
            {
                var hash = 23;
                var geo = _component.geometry;
                if (geo != null)
                {
                    hash = hash * 31 + geo.latchEnterDepth.GetHashCode();
                    hash = hash * 31 + geo.pullStartDepth.GetHashCode();
                    hash = hash * 31 + geo.maxPullDistance.GetHashCode();
                    hash = hash * 31 + geo.snapReleaseDepth.GetHashCode();
                    hash = hash * 31 + geo.falloffPower.GetHashCode();
                    hash = hash * 31 + geo.rimPinchStrength.GetHashCode();
                    hash = hash * 31 + geo.scaleByPlugRadius.GetHashCode();
                    hash = hash * 31 + geo.referencePlugRadius.GetHashCode();
                }

                var bs = _component.blendShapes;
                if (bs != null && bs.extraBlendShapes != null)
                {
                    for (var i = 0; i < bs.extraBlendShapes.Count; i++)
                    {
                        var e = bs.extraBlendShapes[i];
                        if (e == null) continue;
                        hash = hash * 31 + e.targetWeight.GetHashCode();
                        hash = hash * 31 + (e.scaleWithPull ? 1 : 0);
                        hash = hash * 31 + e.triggerPullDistance.GetHashCode();
                        hash = hash * 31 + e.fullPullDistance.GetHashCode();
                    }
                }

                return hash;
            }
        }

        private int ComputeSignature()
        {
            unchecked
            {
                var hash = 17;
                var smr = _component.targetMesh;
                hash = hash * 31 + (smr != null ? smr.GetInstanceID() : 0);
                var sharedMesh = smr != null ? smr.sharedMesh : null;
                hash = hash * 31 + (sharedMesh != null ? sharedMesh.GetInstanceID() : 0);
                hash = hash * 31 + (sharedMesh != null ? sharedMesh.vertexCount : 0);
                hash = hash * 31 + (_component.stretchMask != null ? _component.stretchMask.GetInstanceID() : 0);
                hash = hash * 31 + (int)_component.maskChannelMode;
                hash = hash * 31 + (int)_component.backendMode;
                hash = hash * 31 + (_component.targetSpsSocket != null ? _component.targetSpsSocket.GetInstanceID() : 0);
                hash = hash * 31 + (ShowSubdividedMesh ? 1 : 0);

                // 仅哈希会影响拓扑 / 轴向解析 / 细分缓存的结构字段；拉扯幅度与形态键权重由快速求值路径处理
                var geo = _component.geometry;
                if (geo != null)
                {
                    hash = hash * 31 + geo.autoDetectAxisPolarity.GetHashCode();
                    hash = hash * 31 + geo.invertOutwardAxis.GetHashCode();
                    hash = hash * 31 + geo.overrideSocketAxis.GetHashCode();
                    hash = hash * 31 + geo.localOriginOffset.GetHashCode();
                    hash = hash * 31 + geo.localOutwardAxis.GetHashCode();
                }

                var tess = _component.tessellation;
                if (tess != null)
                {
                    hash = hash * 31 + tess.autoDetectSubmeshIndex.GetHashCode();
                    hash = hash * 31 + tess.manualSubmeshIndex;
                    hash = hash * 31 + tess.buildTimeSubdivLevels;
                    hash = hash * 31 + tess.maxTessellationFactor.GetHashCode();
                    hash = hash * 31 + tess.phongSmoothing.GetHashCode();
                    hash = hash * 31 + (tess.preSubdividedMeshAsset != null ? tess.preSubdividedMeshAsset.GetInstanceID() : 0);
                    hash = hash * 31 + (tess.preSubdividedOriginalMesh != null ? tess.preSubdividedOriginalMesh.GetInstanceID() : 0);
                }

                if (smr != null)
                {
                    hash = hash * 31 + smr.transform.localToWorldMatrix.GetHashCode();
                }

                var sock = _component.targetSpsSocket;
                if (sock != null)
                {
                    hash = hash * 31 + sock.transform.localToWorldMatrix.GetHashCode();
                }

                var bs = _component.blendShapes;
                if (bs != null && bs.extraBlendShapes != null)
                {
                    hash = hash * 31 + bs.extraBlendShapes.Count;
                    for (var i = 0; i < bs.extraBlendShapes.Count; i++)
                    {
                        var e = bs.extraBlendShapes[i];
                        if (e == null) continue;
                        hash = hash * 31 + (e.renderer != null ? e.renderer.GetInstanceID() : 0);
                        hash = hash * 31 + (e.blendShapeName != null ? e.blendShapeName.GetHashCode() : 0);
                    }
                }

                return hash;
            }
        }

        private void Clear()
        {
            if (_mask != null && _mask.LinearTexture != null)
            {
                UnityEngine.Object.DestroyImmediate(_mask.LinearTexture);
            }

            _mask = null;
            _socket = null;
            _localVertices = null;
            _localNormals = null;
            _uvs = null;
            _extraShapes.Clear();
            _vertexHasExtraDelta = null;
            _hasExtraDeltas = false;
            _worldPositions = null;
            _deformedWorldPositions = null;
            _vertexSkinMatrices = null;
            _hasSkinning = false;
            _pull = null;
            _pinch = null;
            _tess = null;
            _stiffness = null;
            _heatSegments = null;
            _heatColors = null;
            _previewEdges = null;
            _affectedVertexIndices = null;
            ClearSubdivCache();
            _lastEvaluatedStretch = -1f;
            StatusMessage = string.Empty;
        }

        private void ClearSubdivCache()
        {
            _subdivLocalVertices = null;
            for (var i = 0; i < _extraShapes.Count; i++) _extraShapes[i].SubdivDeltas = null;
            _subdivWorldPositions = null;
            _subdivDeformedWorldPositions = null;
            _subdivSkinMatrices = null;
            _subdivPull = null;
            _subdivPinch = null;
            _subdivStiffness = null;
            _subdivEdges = null;
            _subdivEdgeIsNew = null;
            OriginalActiveTriangles = 0;
            SubdividedActiveTriangles = 0;
            PreviewSubdivLevels = 0;
            SubdivPreviewSummary = string.Empty;
        }

        private void Rebuild()
        {
            Clear();

            var component = _component;
            if (component == null)
            {
                StatusMessage = "组件为空";
                return;
            }

            var smr = component.targetMesh;
            if (smr == null)
            {
                StatusMessage = "请先指定目标皮肤网格";
                return;
            }

            var mesh = smr.sharedMesh;
            if (mesh == null)
            {
                StatusMessage = "目标渲染器没有网格";
                return;
            }

            Vector3[] vertices;
            Vector3[] normals;
            Vector2[] uvs;
            BoneWeight[] boneWeights;
            try
            {
                vertices = mesh.vertices;
                normals = mesh.normals;
                uvs = mesh.uv;
                boneWeights = mesh.boneWeights;
            }
            catch (Exception)
            {
                StatusMessage = "网格未开启 Read/Write，无法预览";
                return;
            }

            if (vertices.Length == 0 || mesh.subMeshCount == 0)
            {
                StatusMessage = "网格没有可预览的几何数据";
                return;
            }

            if (!SpsTugSocketResolver.TryResolve(component, smr, out var socket, out var resolveError))
            {
                StatusMessage = string.IsNullOrEmpty(resolveError) ? "无法解析 SPS Socket" : resolveError;
                return;
            }

            var geo = component.geometry;
            if (geo != null && geo.overrideSocketAxis)
            {
                socket.OriginLocal += geo.localOriginOffset;
                var axis = geo.localOutwardAxis.sqrMagnitude > 1e-8f ? geo.localOutwardAxis : Vector3.forward;
                socket.OutwardAxisLocal = axis.normalized;
            }

            if (component.stretchMask == null)
            {
                StatusMessage = "未指定遮罩，仅显示 Socket 位置";
            }
            else
            {
                try
                {
                    _mask = SpsTugMask.Load(component.stretchMask, component.maskChannelMode);
                }
                catch (Exception)
                {
                    _mask = null;
                    StatusMessage = "遮罩读取失败，仅显示 Socket 位置";
                }
            }

            if (_mask != null && geo != null && geo.autoDetectAxisPolarity && !geo.overrideSocketAxis)
            {
                SpsTugSocketResolver.ApplyAutoPolarity(socket, _mask, mesh, smr.transform);
            }

            if (geo != null && geo.invertOutwardAxis)
            {
                socket.OutwardAxisLocal = -socket.OutwardAxisLocal;
            }

            _socket = socket;

            var tessSettings = component.tessellation;
            var submeshIndex = 0;
            if (mesh.subMeshCount > 1 && tessSettings != null)
            {
                submeshIndex = tessSettings.autoDetectSubmeshIndex && _mask != null
                    ? SpsTugMeshUtil.FindActiveSubmesh(mesh, _mask, tessSettings.manualSubmeshIndex)
                    : Mathf.Clamp(tessSettings.manualSubmeshIndex, 0, mesh.subMeshCount - 1);
            }
            ActiveSubmeshIndex = submeshIndex;

            int[] triangles;
            try
            {
                triangles = mesh.subMeshCount > 1 ? mesh.GetTriangles(submeshIndex) : mesh.triangles;
            }
            catch (Exception)
            {
                triangles = mesh.triangles;
            }

            var smrTransform = smr.transform;
            _smrLocalToWorld = smrTransform.localToWorldMatrix;
            _worldOrigin = smrTransform.TransformPoint(socket.OriginLocal);
            var axisWorld = smrTransform.TransformDirection(socket.OutwardAxisLocal);
            _worldAxis = axisWorld.sqrMagnitude > 1e-8f ? axisWorld.normalized : smrTransform.forward;
            _worldScale = Mathf.Max(1e-5f, Mathf.Abs(smrTransform.lossyScale.x));
            _entryRadiusWorld = geo != null ? Mathf.Max(0.001f, geo.entryRadius) : 0.012f;

            _localVertices = vertices;
            _localNormals = (normals != null && normals.Length == vertices.Length) ? normals : null;
            _uvs = (uvs != null && uvs.Length == vertices.Length) ? uvs : null;

            var bindposes = mesh.bindposes;
            var bones = smr.bones;
            _hasSkinning = boneWeights != null
                           && boneWeights.Length == vertices.Length
                           && bones != null
                           && bones.Length > 0
                           && bindposes != null
                           && bindposes.Length == bones.Length;

            Matrix4x4[] boneMatrices = null;
            if (_hasSkinning)
            {
                boneMatrices = new Matrix4x4[bones.Length];
                for (var i = 0; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    boneMatrices[i] = bone != null
                        ? bone.localToWorldMatrix * bindposes[i]
                        : _smrLocalToWorld * bindposes[i];
                }
            }

            var inSubmesh = new bool[vertices.Length];
            for (var i = 0; i < triangles.Length; i++)
            {
                var vi = triangles[i];
                if (vi >= 0 && vi < vertices.Length) inSubmesh[vi] = true;
            }

            _pull = new float[vertices.Length];
            _pinch = new float[vertices.Length];
            _tess = new float[vertices.Length];
            _stiffness = new float[vertices.Length];

            // 采样所有指向当前 Target Mesh 的「拉扯联动形态键」顶点偏移
            SampleExtraBlendShapes(mesh, smr, component.blendShapes, vertices.Length);

            var affectedList = new List<int>(512);
            for (var i = 0; i < vertices.Length; i++)
            {
                if (!inSubmesh[i]) continue;
                var p = 0f;
                var g = 0f;
                var t = 0f;
                if (_mask != null && _uvs != null)
                {
                    var uv = _uvs[i];
                    p = _mask.SamplePull(uv.x, uv.y);
                    g = _mask.SamplePinch(uv.x, uv.y);
                    t = _mask.SampleTess(uv.x, uv.y);
                    _pull[i] = p;
                    _pinch[i] = g;
                    _tess[i] = t;
                    _stiffness[i] = _mask.SampleStiffness(uv.x, uv.y);
                }

                var hasExtra = _hasExtraDeltas && _vertexHasExtraDelta[i];
                if (p > 1e-4f || g > 1e-4f || hasExtra) affectedList.Add(i);
            }
            _affectedVertexIndices = affectedList.ToArray();

            _worldPositions = new Vector3[vertices.Length];
            _deformedWorldPositions = new Vector3[vertices.Length];
            if (_hasSkinning) _vertexSkinMatrices = new Matrix4x4[vertices.Length];

            for (var i = 0; i < vertices.Length; i++)
            {
                if (!inSubmesh[i]) continue;

                if (_hasSkinning)
                {
                    var bw = boneWeights[i];
                    var m = ComputeBlendedMatrix(boneMatrices, bw, _smrLocalToWorld);
                    _vertexSkinMatrices[i] = m;
                    var wp = m.MultiplyPoint3x4(vertices[i]);
                    _worldPositions[i] = wp;
                    _deformedWorldPositions[i] = wp;
                }
                else
                {
                    var wp = _smrLocalToWorld.MultiplyPoint3x4(vertices[i]);
                    _worldPositions[i] = wp;
                    _deformedWorldPositions[i] = wp;
                }
            }

            BuildSegments(triangles);

            if (ShowSubdividedMesh && _mask != null && _uvs != null)
            {
                BuildLocalSubdividedPreview(triangles, mesh);
            }

            if (string.IsNullOrEmpty(StatusMessage) && _mask != null && _affectedVertexIndices.Length == 0)
            {
                StatusMessage = "遮罩在当前材质槽内没有非零权重（请检查材质槽或重新烘焙）";
            }
        }

        // ==================================================================
        // 纯内存局部红绿共形细分预览（与构建期完全同源）
        // ==================================================================

        private struct PreviewTri
        {
            public int A, B, C;
            public bool IsRed;
        }

        private void BuildLocalSubdividedPreview(int[] triangles, Mesh sourceMesh)
        {
            ClearSubdivCache();

            var tess = _component.tessellation ?? new SpsTugTessellationSettings();
            var isPathA = IsPreviewingPathA(_component, ActiveSubmeshIndex);
            var isAlreadyPreSubdivided = !isPathA && tess.preSubdividedMeshAsset != null && sourceMesh == tess.preSubdividedMeshAsset;
            var preSubdivOrigVertCount = isAlreadyPreSubdivided && tess.preSubdividedOriginalMesh != null
                ? tess.preSubdividedOriginalMesh.vertexCount
                : int.MaxValue;

            int targetLevels;
            float phongBlend;
            string modeLabel;

            if (isPathA)
            {
                var factor = Mathf.Clamp(tess.maxTessellationFactor, 1f, 24f);
                if (factor <= 1.25f) targetLevels = 0;
                else if (factor <= 3.5f) targetLevels = 1;
                else if (factor <= 9.0f) targetLevels = 2;
                else targetLevels = 3;
                phongBlend = Mathf.Clamp01(tess.phongSmoothing);
                modeLabel = $"GPU 细分 ~{factor:0.#}x";
            }
            else if (isAlreadyPreSubdivided)
            {
                // 已经应用了预细分网格资产：直接展示其加密后的真实拓扑，不再重复叠加细分
                targetLevels = 0;
                phongBlend = 0f;
                modeLabel = "已启用预细分网格";
            }
            else
            {
                targetLevels = Mathf.Clamp(tess.buildTimeSubdivLevels, 0, 3);
                phongBlend = 0.25f;
                modeLabel = $"预细分 {targetLevels} 阶";
            }

            // 1) 提取局部受影响三角形（有任意 Pull/Pinch/Tess 权重的三角形）
            var localVertMap = new Dictionary<int, int>(512);
            var localOrigIndices = new List<int>(512);
            var posList = new List<Vector3>(512);
            var normList = new List<Vector3>(512);
            var uvList = new List<Vector2>(512);
            var skinList = _hasSkinning ? new List<Matrix4x4>(512) : null;
            var pullList = new List<float>(512);
            var pinchList = new List<float>(512);
            var stiffList = new List<float>(512);
            var bandList = new List<float>(512);
            List<Vector3>[] extraDeltaLists = null;
            if (_hasExtraDeltas)
            {
                extraDeltaLists = new List<Vector3>[_extraShapes.Count];
                for (var s = 0; s < _extraShapes.Count; s++) extraDeltaLists[s] = new List<Vector3>(512);
            }

            int GetOrAddLocalVertex(int origIdx)
            {
                if (localVertMap.TryGetValue(origIdx, out var mapped)) return mapped;
                mapped = posList.Count;
                localVertMap.Add(origIdx, mapped);
                localOrigIndices.Add(origIdx);
                posList.Add(_localVertices[origIdx]);
                normList.Add(_localNormals != null ? _localNormals[origIdx] : Vector3.up);
                uvList.Add(_uvs[origIdx]);
                if (_hasSkinning) skinList.Add(_vertexSkinMatrices[origIdx]);
                pullList.Add(_pull[origIdx]);
                pinchList.Add(_pinch[origIdx]);
                stiffList.Add(_stiffness[origIdx]);
                bandList.Add(SpsTugMask.BandWeight(_tess[origIdx]));
                if (extraDeltaLists != null)
                {
                    for (var s = 0; s < _extraShapes.Count; s++)
                    {
                        extraDeltaLists[s].Add(_extraShapes[s].VertexDeltas[origIdx]);
                    }
                }
                return mapped;
            }

            var currentTris = new List<PreviewTri>(512);
            var triCount = triangles.Length / 3;
            for (var t = 0; t < triCount; t++)
            {
                var i0 = triangles[t * 3];
                var i1 = triangles[t * 3 + 1];
                var i2 = triangles[t * 3 + 2];
                if (i0 < 0 || i1 < 0 || i2 < 0 || i0 >= _localVertices.Length || i1 >= _localVertices.Length || i2 >= _localVertices.Length)
                    continue;

                var hasAnyMask = _pull[i0] > 0.005f || _pull[i1] > 0.005f || _pull[i2] > 0.005f
                                 || _pinch[i0] > 0.005f || _pinch[i1] > 0.005f || _pinch[i2] > 0.005f
                                 || _tess[i0] > 0.005f || _tess[i1] > 0.005f || _tess[i2] > 0.005f;
                if (!hasAnyMask) continue;

                var la = GetOrAddLocalVertex(i0);
                var lb = GetOrAddLocalVertex(i1);
                var lc = GetOrAddLocalVertex(i2);

                // 与构建期 ConformalMeshSubdivider & HLSL 一致：过渡带 4m(1-m) > 0.01 触发细分；
                // 对硬边遮罩增加兜底（m 处于 (0.01, 0.99) 或三角形跨边界时也参与细分）
                var inBand = bandList[la] > TessActiveThreshold
                             || bandList[lb] > TessActiveThreshold
                             || bandList[lc] > TessActiveThreshold;
                if (!inBand)
                {
                    var minT = Mathf.Min(_tess[i0], Mathf.Min(_tess[i1], _tess[i2]));
                    var maxT = Mathf.Max(_tess[i0], Mathf.Max(_tess[i1], _tess[i2]));
                    if (maxT - minT > 0.02f) inBand = true;
                }

                currentTris.Add(new PreviewTri { A = la, B = lb, C = lc, IsRed = inBand });
            }

            OriginalActiveTriangles = currentTris.Count;
            if (OriginalActiveTriangles == 0)
            {
                SubdivPreviewSummary = "当前材质槽内没有可细分的受影响面";
                return;
            }

            if (targetLevels == 0 && !isAlreadyPreSubdivided)
            {
                SubdividedActiveTriangles = OriginalActiveTriangles;
                PreviewSubdivLevels = 0;
                SubdivPreviewSummary = isPathA
                    ? "当前 GPU 细分倍率为 1x（未细分），调高「细分密度」可预览加密效果"
                    : "当前细分阶数为 0（未细分），可在「变形模式」页调高阶数或点击「提前生成细分网格」";
                return;
            }

            var originalVertexCount = posList.Count;
            var edgeMidpoints = new Dictionary<long, int>(1024);

            int GetOrCreateMidpoint(int a, int b)
            {
                var lo = a < b ? a : b;
                var hi = a < b ? b : a;
                var key = ((long)lo << 32) | (uint)hi;
                if (edgeMidpoints.TryGetValue(key, out var existing)) return existing;

                var idx = posList.Count;
                edgeMidpoints.Add(key, idx);

                var pa = posList[lo];
                var pb = posList[hi];
                var na = normList[lo];
                var nb = normList[hi];
                var uvMid = 0.5f * (uvList[lo] + uvList[hi]);

                var linear = 0.5f * (pa + pb);
                var pos = phongBlend > 1e-4f
                    ? PhongMidpoint(pa, pb, na, nb, linear, phongBlend)
                    : linear;

                var n = na + nb;
                n = n.sqrMagnitude > 1e-10f ? n.normalized : Vector3.up;

                posList.Add(pos);
                normList.Add(n);
                uvList.Add(uvMid);

                if (_hasSkinning)
                {
                    skinList.Add(LerpMatrix(skinList[lo], skinList[hi], 0.5f));
                }

                // 对新中点重新按 UV 采样遮罩，保证拉伸弧面比线性插值更顺滑
                pullList.Add(_mask.SamplePull(uvMid.x, uvMid.y));
                pinchList.Add(_mask.SamplePinch(uvMid.x, uvMid.y));
                stiffList.Add(_mask.SampleStiffness(uvMid.x, uvMid.y));
                bandList.Add(_mask.SampleTessBand(uvMid.x, uvMid.y));
                if (extraDeltaLists != null)
                {
                    for (var s = 0; s < extraDeltaLists.Length; s++)
                    {
                        var dl = extraDeltaLists[s];
                        dl.Add(0.5f * (dl[lo] + dl[hi]));
                    }
                }

                return idx;
            }

            var appliedLevels = 0;
            for (var level = 0; level < targetLevels; level++)
            {
                var redCount = 0;
                for (var i = 0; i < currentTris.Count; i++)
                {
                    if (currentTris[i].IsRed) redCount++;
                }

                if (redCount == 0) break;
                if (currentTris.Count + redCount * 3 > MaxSubdivPreviewTriangles) break;

                for (var i = 0; i < currentTris.Count; i++)
                {
                    var tri = currentTris[i];
                    if (!tri.IsRed) continue;
                    GetOrCreateMidpoint(tri.A, tri.B);
                    GetOrCreateMidpoint(tri.B, tri.C);
                    GetOrCreateMidpoint(tri.C, tri.A);
                }

                var next = new List<PreviewTri>(currentTris.Count + redCount * 3);
                for (var i = 0; i < currentTris.Count; i++)
                {
                    var tri = currentTris[i];
                    var childRed = tri.IsRed;
                    var hasAB = TryGetMid(edgeMidpoints, tri.A, tri.B, out var mAB);
                    var hasBC = TryGetMid(edgeMidpoints, tri.B, tri.C, out var mBC);
                    var hasCA = TryGetMid(edgeMidpoints, tri.C, tri.A, out var mCA);
                    var splits = (hasAB ? 1 : 0) + (hasBC ? 1 : 0) + (hasCA ? 1 : 0);

                    if (splits == 0)
                    {
                        next.Add(tri);
                    }
                    else if (splits == 3)
                    {
                        next.Add(new PreviewTri { A = tri.A, B = mAB, C = mCA, IsRed = childRed });
                        next.Add(new PreviewTri { A = tri.B, B = mBC, C = mAB, IsRed = childRed });
                        next.Add(new PreviewTri { A = tri.C, B = mCA, C = mBC, IsRed = childRed });
                        next.Add(new PreviewTri { A = mAB, B = mBC, C = mCA, IsRed = childRed });
                    }
                    else if (splits == 1)
                    {
                        if (hasAB)
                        {
                            next.Add(new PreviewTri { A = tri.A, B = mAB, C = tri.C, IsRed = false });
                            next.Add(new PreviewTri { A = mAB, B = tri.B, C = tri.C, IsRed = false });
                        }
                        else if (hasBC)
                        {
                            next.Add(new PreviewTri { A = tri.B, B = mBC, C = tri.A, IsRed = false });
                            next.Add(new PreviewTri { A = mBC, B = tri.C, C = tri.A, IsRed = false });
                        }
                        else
                        {
                            next.Add(new PreviewTri { A = tri.C, B = mCA, C = tri.B, IsRed = false });
                            next.Add(new PreviewTri { A = mCA, B = tri.A, C = tri.B, IsRed = false });
                        }
                    }
                    else
                    {
                        if (hasAB && hasBC)
                        {
                            next.Add(new PreviewTri { A = tri.B, B = mBC, C = mAB, IsRed = false });
                            next.Add(new PreviewTri { A = tri.A, B = mAB, C = mBC, IsRed = false });
                            next.Add(new PreviewTri { A = tri.A, B = mBC, C = tri.C, IsRed = false });
                        }
                        else if (hasBC && hasCA)
                        {
                            next.Add(new PreviewTri { A = tri.C, B = mCA, C = mBC, IsRed = false });
                            next.Add(new PreviewTri { A = tri.B, B = mBC, C = mCA, IsRed = false });
                            next.Add(new PreviewTri { A = tri.B, B = mCA, C = tri.A, IsRed = false });
                        }
                        else
                        {
                            next.Add(new PreviewTri { A = tri.A, B = mAB, C = mCA, IsRed = false });
                            next.Add(new PreviewTri { A = tri.C, B = mCA, C = mAB, IsRed = false });
                            next.Add(new PreviewTri { A = tri.C, B = mAB, C = tri.B, IsRed = false });
                        }
                    }
                }

                currentTris = next;
                appliedLevels++;
            }

            // 构建细分预览数组与去重边
            var count = posList.Count;
            _subdivLocalVertices = posList.ToArray();
            if (extraDeltaLists != null)
            {
                for (var s = 0; s < _extraShapes.Count; s++)
                {
                    _extraShapes[s].SubdivDeltas = extraDeltaLists[s].ToArray();
                }
            }
            _subdivWorldPositions = new Vector3[count];
            _subdivDeformedWorldPositions = new Vector3[count];
            _subdivSkinMatrices = _hasSkinning ? skinList.ToArray() : null;
            _subdivPull = pullList.ToArray();
            _subdivPinch = pinchList.ToArray();
            _subdivStiffness = stiffList.ToArray();

            for (var i = 0; i < count; i++)
            {
                var wp = _hasSkinning
                    ? _subdivSkinMatrices[i].MultiplyPoint3x4(_subdivLocalVertices[i])
                    : _smrLocalToWorld.MultiplyPoint3x4(_subdivLocalVertices[i]);
                _subdivWorldPositions[i] = wp;
                _subdivDeformedWorldPositions[i] = wp;
            }

            var seenEdges = new HashSet<long>();
            var edgeIdx = new List<int>(Mathf.Min(MaxSubdivPreviewEdges, currentTris.Count * 2) * 2);
            var edgeNew = new List<bool>(Mathf.Min(MaxSubdivPreviewEdges, currentTris.Count * 2));

            void PushEdge(int u, int v)
            {
                if (u == v || edgeNew.Count >= MaxSubdivPreviewEdges) return;
                var lo = u < v ? u : v;
                var hi = u < v ? v : u;
                var key = ((long)lo << 32) | (uint)hi;
                if (!seenEdges.Add(key)) return;
                edgeIdx.Add(u);
                edgeIdx.Add(v);
                var isNewEdge = isAlreadyPreSubdivided
                    ? ((u < localOrigIndices.Count && localOrigIndices[u] >= preSubdivOrigVertCount) ||
                       (v < localOrigIndices.Count && localOrigIndices[v] >= preSubdivOrigVertCount))
                    : (u >= originalVertexCount || v >= originalVertexCount);
                edgeNew.Add(isNewEdge);
            }

            for (var i = 0; i < currentTris.Count; i++)
            {
                var tri = currentTris[i];
                PushEdge(tri.A, tri.B);
                PushEdge(tri.B, tri.C);
                PushEdge(tri.C, tri.A);
            }

            _subdivEdges = edgeIdx.ToArray();
            _subdivEdgeIsNew = edgeNew.ToArray();
            SubdividedActiveTriangles = currentTris.Count;
            PreviewSubdivLevels = appliedLevels;

            if (isAlreadyPreSubdivided)
            {
                SubdivPreviewSummary = $"已启用预细分网格：遮罩区共 {SubdividedActiveTriangles} 面（青色为加密新边，上传零额外耗时）";
            }
            else
            {
                var note = (!isPathA && sourceMesh != null && sourceMesh.blendShapeCount > 60)
                    ? $"（含 {sourceMesh.blendShapeCount} 个形态键，建议在「变形模式」点击「提前生成细分网格」）"
                    : string.Empty;

                SubdivPreviewSummary = $"{modeLabel}：{OriginalActiveTriangles} → {SubdividedActiveTriangles} 面{note}";
            }
        }

        private static bool IsPreviewingPathA(SpsSocketTugComponent comp, int submeshIndex)
        {
            if (comp == null) return false;
            if (comp.backendMode == SpsTugBackendMode.GpuShaderTessellation) return true;
            if (comp.backendMode == SpsTugBackendMode.BuildTimeSubdivBlendShape
                || comp.backendMode == SpsTugBackendMode.ProceduralBonePhysBone)
                return false;

            var smr = comp.targetMesh;
            var mats = smr != null ? smr.sharedMaterials : null;
            if (mats == null || mats.Length == 0) return false;
            var mat = mats[Mathf.Clamp(submeshIndex, 0, mats.Length - 1)];
            if (mat == null || mat.shader == null) return false;

            if (comp.backendMode == SpsTugBackendMode.AutoAggressive)
            {
                return SpsTugShaderLibrary.IsUnityBuiltin(mat.shader)
                       || SpsTugShaderLibrary.IsLilToon(mat.shader)
                       || SpsTugShaderLibrary.IsPoiyomi(mat.shader);
            }

            return SpsTugShaderLibrary.IsUnityBuiltin(mat.shader);
        }

        private static bool TryGetMid(Dictionary<long, int> map, int a, int b, out int mid)
        {
            var lo = a < b ? a : b;
            var hi = a < b ? b : a;
            return map.TryGetValue(((long)lo << 32) | (uint)hi, out mid);
        }

        private static Vector3 PhongMidpoint(Vector3 pa, Vector3 pb, Vector3 na, Vector3 nb, Vector3 linear, float blend)
        {
            var hasA = na.sqrMagnitude > 1e-10f;
            var hasB = nb.sqrMagnitude > 1e-10f;
            if (!hasA && !hasB) return linear;

            var projA = hasA ? linear - Vector3.Dot(linear - pa, na.normalized) * na.normalized : linear;
            var projB = hasB ? linear - Vector3.Dot(linear - pb, nb.normalized) * nb.normalized : linear;
            var rounded = 0.5f * (projA + projB);
            return Vector3.LerpUnclamped(linear, rounded, blend);
        }

        private static Matrix4x4 LerpMatrix(Matrix4x4 a, Matrix4x4 b, float t)
        {
            var m = new Matrix4x4();
            for (var i = 0; i < 16; i++) m[i] = Mathf.LerpUnclamped(a[i], b[i], t);
            return m;
        }

        private void EvaluateDeformedPositions(float stretch01)
        {
            if (_component == null || _socket == null) return;

            var geo = _component.geometry ?? new SpsTugGeometrySettings();
            var dyn = _component.dynamics ?? new SpsTugDynamicsSettings();

            var releaseDepth = geo.GetEffectiveReleaseDepth();
            var depth = Mathf.Lerp(geo.pullStartDepth, releaseDepth, stretch01);
            var totalPullSpan = Mathf.Max(1e-4f, releaseDepth - geo.pullStartDepth);
            var currentPullDist = Mathf.Max(0f, depth - geo.pullStartDepth);

            float[] extraWeights = null;
            if (_hasExtraDeltas && _extraShapes.Count > 0 && stretch01 > 1e-4f)
            {
                extraWeights = new float[_extraShapes.Count];
                for (var s = 0; s < _extraShapes.Count; s++)
                {
                    var e = _extraShapes[s].Entry;
                    var factor = e.scaleWithPull
                        ? Vrc.SpsSocketTug.Editor.VrcFuryInterop.TugAnimatorGenerator.EvaluateExtraPullFactor(e, currentPullDist, totalPullSpan)
                        : 1f;
                    extraWeights[s] = Mathf.Clamp(e.targetWeight, 0f, 100f) * 0.01f * factor;
                }
            }

            var evalParams = new SpsTugEvalParams
            {
                PullLatch = 1f,
                Depth = depth,
                PlugRadius = geo.referencePlugRadius,
                SignedVelocity = 0f,
                MaxPullDist = geo.maxPullDistance,
                StartPullDepth = geo.pullStartDepth,
                ReleaseDepth = releaseDepth,
                FalloffPower = geo.falloffPower,
                PinchStrength = geo.rimPinchStrength,
                VelPullFactor = dyn.velocityPullBoost,
                PushInStrength = dyn.pushInStrength,
                RefPlugRadius = geo.referencePlugRadius,
                ScaleByRadius = geo.scaleByPlugRadius ? 1f : 0f,
                SocketLocalOrigin = _socket.OriginLocal,
                SocketLocalAxis = _socket.OutwardAxisLocal
            };

            if (_affectedVertexIndices != null && _affectedVertexIndices.Length > 0)
            {
                if (stretch01 <= 1e-4f)
                {
                    for (var k = 0; k < _affectedVertexIndices.Length; k++)
                    {
                        var idx = _affectedVertexIndices[k];
                        _deformedWorldPositions[idx] = _worldPositions[idx];
                    }
                }
                else
                {
                    for (var k = 0; k < _affectedVertexIndices.Length; k++)
                    {
                        var i = _affectedVertexIndices[k];
                        var baseLocal = _localVertices[i];
                        if (extraWeights != null)
                        {
                            for (var s = 0; s < extraWeights.Length; s++)
                            {
                                var w = extraWeights[s];
                                if (w > 1e-5f) baseLocal += _extraShapes[s].VertexDeltas[i] * w;
                            }
                        }
                        var deformedLocal = SpsTugDeformationMath.Evaluate(
                            baseLocal, _pull[i], _pinch[i], _stiffness[i], evalParams);
                        _deformedWorldPositions[i] = _hasSkinning
                            ? _vertexSkinMatrices[i].MultiplyPoint3x4(deformedLocal)
                            : _smrLocalToWorld.MultiplyPoint3x4(deformedLocal);
                    }
                }
            }

            if (_subdivLocalVertices != null && _subdivLocalVertices.Length > 0)
            {
                if (stretch01 <= 1e-4f)
                {
                    Array.Copy(_subdivWorldPositions, _subdivDeformedWorldPositions, _subdivLocalVertices.Length);
                }
                else
                {
                    for (var i = 0; i < _subdivLocalVertices.Length; i++)
                    {
                        var baseLocal = _subdivLocalVertices[i];
                        if (extraWeights != null)
                        {
                            for (var s = 0; s < extraWeights.Length; s++)
                            {
                                var w = extraWeights[s];
                                var sd = _extraShapes[s].SubdivDeltas;
                                if (w > 1e-5f && sd != null && i < sd.Length) baseLocal += sd[i] * w;
                            }
                        }
                        var deformedLocal = SpsTugDeformationMath.Evaluate(
                            baseLocal, _subdivPull[i], _subdivPinch[i], _subdivStiffness[i], evalParams);
                        _subdivDeformedWorldPositions[i] = _hasSkinning
                            ? _subdivSkinMatrices[i].MultiplyPoint3x4(deformedLocal)
                            : _smrLocalToWorld.MultiplyPoint3x4(deformedLocal);
                    }
                }
            }
        }

        private void SampleExtraBlendShapes(Mesh mesh, SkinnedMeshRenderer mainSmr, SpsTugBlendShapeSettings bs, int vertexCount)
        {
            _hasExtraDeltas = false;
            _extraShapes.Clear();
            _vertexHasExtraDelta = null;

            if (mesh == null || bs == null || bs.extraBlendShapes == null || bs.extraBlendShapes.Count == 0) return;

            for (var i = 0; i < bs.extraBlendShapes.Count; i++)
            {
                var entry = bs.extraBlendShapes[i];
                if (entry == null || string.IsNullOrEmpty(entry.blendShapeName)) continue;
                if (entry.renderer != null && entry.renderer != mainSmr) continue;

                var shapeIdx = mesh.GetBlendShapeIndex(entry.blendShapeName);
                if (shapeIdx < 0) continue;
                var frameCount = mesh.GetBlendShapeFrameCount(shapeIdx);
                if (frameCount <= 0) continue;

                var frameDeltas = new Vector3[vertexCount];
                mesh.GetBlendShapeFrameVertices(shapeIdx, frameCount - 1, frameDeltas, null, null);

                if (_vertexHasExtraDelta == null) _vertexHasExtraDelta = new bool[vertexCount];
                for (var v = 0; v < vertexCount; v++)
                {
                    if (frameDeltas[v].sqrMagnitude > 1e-10f) _vertexHasExtraDelta[v] = true;
                }

                _extraShapes.Add(new PreviewExtraShape
                {
                    Entry = entry,
                    VertexDeltas = frameDeltas
                });
                _hasExtraDeltas = true;
            }
        }

        private static Matrix4x4 ComputeBlendedMatrix(Matrix4x4[] boneMatrices, BoneWeight bw, Matrix4x4 fallback)
        {
            var m = new Matrix4x4();
            var used = 0f;

            AccumulateMatrix(ref m, boneMatrices, bw.boneIndex0, bw.weight0, ref used);
            AccumulateMatrix(ref m, boneMatrices, bw.boneIndex1, bw.weight1, ref used);
            AccumulateMatrix(ref m, boneMatrices, bw.boneIndex2, bw.weight2, ref used);
            AccumulateMatrix(ref m, boneMatrices, bw.boneIndex3, bw.weight3, ref used);

            if (used <= 1e-5f) return fallback;
            if (Mathf.Abs(used - 1f) > 1e-4f)
            {
                var inv = 1f / used;
                for (var idx = 0; idx < 16; idx++) m[idx] *= inv;
            }
            m.m33 = 1f;
            return m;
        }

        private static void AccumulateMatrix(ref Matrix4x4 accum, Matrix4x4[] matrices, int boneIndex, float weight, ref float used)
        {
            if (weight <= 0f || boneIndex < 0 || boneIndex >= matrices.Length) return;
            var src = matrices[boneIndex];
            accum.m00 += src.m00 * weight; accum.m01 += src.m01 * weight; accum.m02 += src.m02 * weight; accum.m03 += src.m03 * weight;
            accum.m10 += src.m10 * weight; accum.m11 += src.m11 * weight; accum.m12 += src.m12 * weight; accum.m13 += src.m13 * weight;
            accum.m20 += src.m20 * weight; accum.m21 += src.m21 * weight; accum.m22 += src.m22 * weight; accum.m23 += src.m23 * weight;
            used += weight;
        }

        private void BuildSegments(int[] triangles)
        {
            var triCount = triangles.Length / 3;
            if (triCount <= 0) return;

            var step = Mathf.Max(1, triCount / 200000);
            var seenHeat = new HashSet<long>();
            var seenDeform = new HashSet<long>();
            var heatPositions = new List<Vector3>(Mathf.Min(MaxHeatSegments, 2048) * 2);
            var heatColors = new List<Color>(Mathf.Min(MaxHeatSegments, 2048));
            var previewEdges = new List<int>(Mathf.Min(MaxPreviewSegments, 2048) * 2);

            // 仅把遮罩覆盖区（含过渡带）纳入预览线框，保证与「细分网格」预览区域严格一致，
            // 避免全脸级联动形态键（如 vrc.v_ou 覆盖数千顶点）挤爆边上限把拉扯区截断。
            for (var tri = 0; tri < triCount; tri += step)
            {
                var baseIndex = tri * 3;
                if (baseIndex + 2 >= triangles.Length) break;

                var a = triangles[baseIndex];
                var b = triangles[baseIndex + 1];
                var c = triangles[baseIndex + 2];

                if (a < 0 || b < 0 || c < 0) continue;
                if (a >= _worldPositions.Length || b >= _worldPositions.Length || c >= _worldPositions.Length) continue;

                var hasAnyMask = _pull[a] > 0.005f || _pull[b] > 0.005f || _pull[c] > 0.005f
                                 || _pinch[a] > 0.005f || _pinch[b] > 0.005f || _pinch[c] > 0.005f
                                 || _tess[a] > 0.005f || _tess[b] > 0.005f || _tess[c] > 0.005f;
                if (!hasAnyMask) continue;

                var pull = (_pull[a] + _pull[b] + _pull[c]) / 3f;
                var pinch = (_pinch[a] + _pinch[b] + _pinch[c]) / 3f;
                var tess = (_tess[a] + _tess[b] + _tess[c]) / 3f;

                var color = new Color(
                    Mathf.Clamp01(0.15f + pull * 0.95f),
                    Mathf.Clamp01(0.15f + pinch * 0.85f),
                    Mathf.Clamp01(0.25f + tess * 0.7f),
                    0.82f);

                var isHeatTri = pull + pinch + tess > 0.005f;
                AddEdge(a, b, seenHeat, seenDeform, heatPositions, heatColors, color, previewEdges, isHeatTri, true);
                AddEdge(b, c, seenHeat, seenDeform, heatPositions, heatColors, color, previewEdges, isHeatTri, true);
                AddEdge(c, a, seenHeat, seenDeform, heatPositions, heatColors, color, previewEdges, isHeatTri, true);
            }

            _heatSegments = heatPositions.ToArray();
            _heatColors = heatColors.ToArray();
            _previewEdges = previewEdges.ToArray();
        }

        private void AddEdge(
            int a, int b, HashSet<long> seenHeat, HashSet<long> seenDeform,
            List<Vector3> positions, List<Color> colors, Color color,
            List<int> previewEdges, bool addHeat, bool addDeform)
        {
            if (a == b) return;
            var key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

            if (addHeat && colors.Count < MaxHeatSegments && seenHeat.Add(key))
            {
                positions.Add(_worldPositions[a]);
                positions.Add(_worldPositions[b]);
                colors.Add(color);
            }

            if (addDeform && previewEdges.Count / 2 < MaxPreviewSegments && seenDeform.Add(key))
            {
                previewEdges.Add(a);
                previewEdges.Add(b);
            }
        }

        private void OnSceneGui(SceneView sceneView)
        {
            if (_component == null || !_component.enabled || !_component.gameObject.activeInHierarchy || Application.isPlaying) return;
            if (Event.current != null && Event.current.type != EventType.Repaint) return;

            try
            {
                EnsureFresh();
            }
            catch (Exception)
            {
                return;
            }

            if (_socket == null) return;

            Handles.matrix = Matrix4x4.identity;
            Handles.lighting = false;

            if (ShowAxisMarkers)
            {
                DrawAxisMarkers();
            }

            if (!string.IsNullOrEmpty(StatusMessage))
            {
                var labelStyle = LabelStyle;
                if (labelStyle != null)
                {
                    var rim = _entryRadiusWorld * _worldScale;
                    Handles.Label(_worldOrigin + Vector3.up * (rim * 2.2f + 0.018f), "SPS 预览：" + StatusMessage, labelStyle);
                }
            }

            // 遮罩热力图
            if (ShowHeatmap && _heatSegments != null && _heatSegments.Length > 0)
            {
                for (var i = 0; i + 1 < _heatSegments.Length; i += 2)
                {
                    Handles.color = _heatColors[i / 2];
                    Handles.DrawLine(_heatSegments[i], _heatSegments[i + 1]);
                }
            }

            // 细分后网格结果（开启且存在细分数据时，直接绘制加密后的真实线框，支持同步拉伸变形）
            var drewSubdivided = false;
            if (ShowSubdividedMesh && _subdivEdges != null && _subdivEdges.Length > 0)
            {
                var positions = ShowDeformation && _subdivDeformedWorldPositions != null
                    ? _subdivDeformedWorldPositions
                    : _subdivWorldPositions;

                if (positions != null)
                {
                    var newEdgeColor = ShowDeformation
                        ? new Color(0.32f, 0.94f, 0.92f, 0.92f)
                        : new Color(0.75f, 0.48f, 1f, 0.88f);
                    var baseEdgeColor = ShowDeformation
                        ? new Color(1f, 0.84f, 0.28f, 0.88f)
                        : new Color(0.45f, 0.78f, 1f, 0.72f);

                    for (var i = 0; i + 1 < _subdivEdges.Length; i += 2)
                    {
                        var edgeIndex = i / 2;
                        Handles.color = _subdivEdgeIsNew != null && edgeIndex < _subdivEdgeIsNew.Length && _subdivEdgeIsNew[edgeIndex]
                            ? newEdgeColor
                            : baseEdgeColor;
                        Handles.DrawLine(positions[_subdivEdges[i]], positions[_subdivEdges[i + 1]]);
                    }
                    drewSubdivided = true;
                }
            }

            // 未开启细分预览（或细分阶数为 0）时，绘制原始拓扑的拉伸变形线框
            if (!drewSubdivided && ShowDeformation && _previewEdges != null && _previewEdges.Length > 0 && _deformedWorldPositions != null)
            {
                Handles.color = new Color(1f, 0.84f, 0.24f, 0.9f);
                for (var i = 0; i + 1 < _previewEdges.Length; i += 2)
                {
                    var a = _previewEdges[i];
                    var b = _previewEdges[i + 1];
                    Handles.DrawLine(_deformedWorldPositions[a], _deformedWorldPositions[b]);
                }
            }

            Handles.lighting = true;
        }

        private void DrawAxisMarkers()
        {
            var geo = _component.geometry ?? new SpsTugGeometrySettings();
            var bs = _component.blendShapes;
            var rim = Mathf.Max(0.001f, geo.entryRadius) * _worldScale;
            var releaseDepth = geo.GetEffectiveReleaseDepth();

            Handles.color = new Color(0.24f, 0.82f, 1f, 0.14f);
            Handles.DrawSolidDisc(_worldOrigin, _worldAxis, rim);
            Handles.color = new Color(0.24f, 0.82f, 1f, 0.9f);
            Handles.DrawWireDisc(_worldOrigin, _worldAxis, rim);

            var pLatch = _worldOrigin + _worldAxis * (geo.latchEnterDepth * _worldScale);
            var pStart = _worldOrigin + _worldAxis * (geo.pullStartDepth * _worldScale);
            var pMax = _worldOrigin + _worldAxis * (releaseDepth * _worldScale);
            var pCurrent = _worldOrigin + _worldAxis * (Mathf.Lerp(geo.pullStartDepth, releaseDepth, Mathf.Clamp01(Stretch)) * _worldScale);

            Handles.color = new Color(0.35f, 0.75f, 1f, 0.65f);
            Handles.DrawDottedLine(pLatch, pStart, 3f);

            Handles.color = new Color(1f, 0.62f, 0.2f, 0.95f);
            Handles.DrawLine(pStart, pMax);

            var arrowSize = Mathf.Max(0.005f, rim * 0.6f);
            Handles.color = new Color(1f, 0.42f, 0.36f, 0.95f);
            Handles.DrawWireDisc(pMax, _worldAxis, rim * 0.7f);

            if (Stretch > 0.01f)
            {
                Handles.color = new Color(1f, 0.88f, 0.25f, 0.95f);
                Handles.DrawWireDisc(pCurrent, _worldAxis, rim * 0.45f);
            }

            Handles.color = new Color(0.25f, 0.82f, 1f, 0.9f);
            Handles.DrawWireDisc(pLatch, _worldAxis, arrowSize * 0.55f);

            Handles.color = new Color(1f, 0.78f, 0.2f, 0.9f);
            Handles.DrawWireDisc(pStart, _worldAxis, arrowSize * 0.6f);

            var tickStyle = TickLabelStyle;
            if (tickStyle != null)
            {
                var side = Vector3.Cross(_worldAxis, Vector3.up);
                if (side.sqrMagnitude < 1e-4f) side = Vector3.Cross(_worldAxis, Vector3.right);
                side = side.normalized * (rim + 0.006f);

                var latchLbl = SpsTugL10n.T("锁存", "ラッチ", "Latch", "래치");
                var limitLbl = SpsTugL10n.T("极限", "限界", "Limit", "한계");
                var wrapLbl = SpsTugL10n.T("预包裹", "プリ開", "Pre-Open", "사전개방");

                Handles.Label(pLatch + side, $"{latchLbl} {geo.latchEnterDepth * 1000f:F0}mm", tickStyle);
                Handles.Label(pMax + side, $"{limitLbl} {releaseDepth * 1000f:+0;-0;0}mm", tickStyle);

                if (bs != null && bs.enablePreTugBlendShape && !string.IsNullOrEmpty(bs.preTugBlendShapeName))
                {
                    var pWrap = _worldOrigin + _worldAxis * (bs.preTugLeadDepth * _worldScale);
                    Handles.color = new Color(0.78f, 0.48f, 1f, 0.95f);
                    Handles.DrawWireDisc(pWrap, _worldAxis, arrowSize * 0.75f);
                    Handles.Label(pWrap - side, $"{wrapLbl} {bs.preTugLeadDepth * 1000f:F0}mm", tickStyle);
                }
            }
        }

        public bool TryGetSocketWorld(out Vector3 origin, out Vector3 axis)
        {
            origin = _worldOrigin;
            axis = _worldAxis;
            return _socket != null;
        }
    }
}
