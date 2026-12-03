using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Core
{
    /// <summary>
    /// VRCFury 内部类型反射适配器（集中管理全部非公开 API 访问、Schema 校验与版本诊断日志）。
    ///
    /// VRCFury 的 <c>VF.Component.VRCFuryHapticSocket</c> 与 <c>VF.Model.VRCFury.content.smoothedPrms</c>
    /// 属于内部类型，未通过 <c>com.vrcfury.api</c> 暴露。集中在此处可避免反射散落、并在上游版本变更时
    /// 输出包含缺失符号名与当前已安装 VRCFury 版本的结构化告警。
    /// </summary>
    internal static class VrcFuryReflectionAdapter
    {
        private const string LogPrefix = "[SPS Socket Tug]";
        private const string VrcFuryPackageJsonPath = "Packages/com.vrcfury.vrcfury/package.json";
        private const string SocketTypeFullName = "VF.Component.VRCFuryHapticSocket";
        private const string SocketTypeShortName = "VRCFuryHapticSocket";
        private const string VrcFuryModelFullName = "VF.Model.VRCFury";

        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static string _cachedVrcFuryVersion;
        private static bool _versionLoaded;

        private static Type _cachedSocketType;
        private static Type _validatedSocketSchemaType;
        private static MemberInfo _socketPosMember;
        private static MemberInfo _socketRotMember;
        private static FieldInfo _socketAddLightField;

        private static readonly HashSet<string> WarnedKeys = new HashSet<string>();

        /// <summary>当前工程安装的 VRCFury 包版本（用于结构化告警诊断）。</summary>
        internal static string InstalledVrcFuryVersion
        {
            get
            {
                if (_versionLoaded) return _cachedVrcFuryVersion;
                _versionLoaded = true;
                _cachedVrcFuryVersion = ReadInstalledPackageVersion(VrcFuryPackageJsonPath);
                return _cachedVrcFuryVersion;
            }
        }

        internal static Type FindSocketType()
        {
            // 只缓存成功结果：早期一次失败（例如程序集未加载完）不能把 null 永久缓存下来。
            if (_cachedSocketType != null) return _cachedSocketType;

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var asm in assemblies)
            {
                var direct = asm.GetType(SocketTypeFullName, false);
                if (direct != null)
                {
                    _cachedSocketType = direct;
                    EnsureSocketSchemaValidated(_cachedSocketType);
                    return _cachedSocketType;
                }
            }

            // 兜底：部分版本可能改了命名空间，按短类型名扫描。
            foreach (var asm in assemblies)
            {
                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }
                catch (Exception)
                {
                    continue;
                }

                for (var i = 0; i < types.Length; i++)
                {
                    var t = types[i];
                    if (t != null && t.Name == SocketTypeShortName)
                    {
                        _cachedSocketType = t;
                        WarnOnce("socket-namespace-changed",
                            $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                            $"预期类型 '{SocketTypeFullName}' 已变更路径，已通过短名回退匹配至 '{t.FullName}'。");
                        EnsureSocketSchemaValidated(_cachedSocketType);
                        return _cachedSocketType;
                    }
                }
            }

#if SPS_TUG_HAS_VRCFURY
            WarnOnce("socket-type-missing",
                $"VRCFury Schema 校验失败（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                $"未找到内部类型 '{SocketTypeFullName}'。请检查 VRCFury 是否完整安装或需要更新本插件。");
#endif
            return null;
        }

        internal static bool HasSocketOn(GameObject go)
        {
            if (go == null) return false;
            var socketType = FindSocketType();
            if (socketType != null)
            {
                return go.GetComponent(socketType) != null;
            }

            foreach (var component in go.GetComponents<Component>())
            {
                if (component == null) continue;
                var t = component.GetType();
                if (t.FullName == SocketTypeFullName || t.Name == SocketTypeShortName) return true;
            }

            return false;
        }

        internal static bool TryReadSocketOffsets(Component socket, out Vector3 positionOffset, out Vector3 rotationEulerOffset)
        {
            positionOffset = Vector3.zero;
            rotationEulerOffset = Vector3.zero;
            if (socket == null) return false;

            EnsureSocketSchemaValidated(socket.GetType());

            var okPos = TryReadVector3Member(socket, _socketPosMember, out positionOffset);
            var okRot = TryReadVector3Member(socket, _socketRotMember, out rotationEulerOffset);
            return okPos || okRot;
        }

        internal static bool TryReadSocketAddLight(Component socket, out string addLightValue)
        {
            addLightValue = null;
            if (socket == null) return false;

            EnsureSocketSchemaValidated(socket.GetType());
            if (_socketAddLightField == null) return false;

            var value = _socketAddLightField.GetValue(socket);
            addLightValue = value != null ? value.ToString() : "?";
            return true;
        }

        /// <summary>
        /// 向 VRCFury FullController 的 <c>smoothedPrms</c> 追加一条速度平滑配置。
        /// 任一内部字段/枚举缺失时记录包含 VRCFury 版本与缺失符号的结构化警告并安全跳过。
        /// </summary>
        internal static bool TryAddVelocitySmoothing(GameObject bridgeGo, string paramName, float smoothingSeconds)
        {
            if (bridgeGo == null || string.IsNullOrEmpty(paramName)) return false;

            try
            {
                var component = bridgeGo.GetComponents<MonoBehaviour>()
                    .FirstOrDefault(c => c != null && c.GetType().FullName == VrcFuryModelFullName);
                if (component == null)
                {
                    WarnOnce("vf-model-missing",
                        $"VRCFury Schema 校验失败（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                        $"桥接物体上未找到 '{VrcFuryModelFullName}'，已跳过速度平滑（smoothedPrms）。");
                    return false;
                }

                var contentField = component.GetType().GetField("content", InstanceFlags);
                if (contentField == null)
                {
                    WarnOnce("vf-content-missing",
                        $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                        $"'{VrcFuryModelFullName}' 缺少字段 'content'，已跳过速度平滑配置。");
                    return false;
                }

                var content = contentField.GetValue(component);
                if (content == null)
                {
                    WarnOnce("vf-content-null",
                        $"VRCFury FullController.content 为空（com.vrcfury.vrcfury {InstalledVrcFuryVersion}），已跳过速度平滑配置。");
                    return false;
                }

                var smoothedField = content.GetType().GetField("smoothedPrms", InstanceFlags);
                if (smoothedField == null)
                {
                    WarnOnce("vf-smoothedprms-missing",
                        $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                        $"类型 '{content.GetType().FullName}' 缺少字段 'smoothedPrms'，已跳过速度平滑配置。");
                    return false;
                }

                var list = smoothedField.GetValue(content) as IList;
                if (list == null)
                {
                    WarnOnce("vf-smoothedprms-null",
                        $"VRCFury 字段 'smoothedPrms' 不是有效的 IList（com.vrcfury.vrcfury {InstalledVrcFuryVersion}），已跳过速度平滑配置。");
                    return false;
                }

                var listType = list.GetType();
                var elementType = listType.IsGenericType
                    ? listType.GetGenericArguments()[0]
                    : listType.GetElementType();
                if (elementType == null)
                {
                    WarnOnce("vf-smoothedprms-elem-missing",
                        $"VRCFury 字段 'smoothedPrms' 无法解析元素类型（com.vrcfury.vrcfury {InstalledVrcFuryVersion}），已跳过速度平滑配置。");
                    return false;
                }

                var nameField = elementType.GetField("name", InstanceFlags);
                var durField = elementType.GetField("smoothingDuration", InstanceFlags);
                var rangeField = elementType.GetField("range", InstanceFlags);
                if (nameField == null || durField == null)
                {
                    WarnOnce("vf-smoothedprms-fields-missing",
                        $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                        $"类型 '{elementType.FullName}' 缺少字段 'name' 或 'smoothingDuration'，已跳过速度平滑配置。");
                    return false;
                }

                var entry = Activator.CreateInstance(elementType, true);
                nameField.SetValue(entry, paramName);
                durField.SetValue(entry, Mathf.Clamp(smoothingSeconds, 0.01f, 2f));

                if (rangeField != null && rangeField.FieldType.IsEnum)
                {
                    // 速度是有符号量，用 -10000~10000 的范围最安全（ZeroToInfinity 会把负值截断）
                    if (Enum.IsDefined(rangeField.FieldType, "Neg10kTo10k"))
                    {
                        rangeField.SetValue(entry, Enum.Parse(rangeField.FieldType, "Neg10kTo10k"));
                    }
                    else
                    {
                        WarnOnce("vf-smoothedprms-enum-missing",
                            $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                            $"枚举 '{rangeField.FieldType.FullName}' 缺少值 'Neg10kTo10k'，速度平滑将沿用默认范围。");
                    }
                }
                else
                {
                    WarnOnce("vf-smoothedprms-range-missing",
                        $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                        $"类型 '{elementType.FullName}' 缺少枚举字段 'range'，速度平滑将沿用默认范围。");
                }

                list.Add(entry);
                EditorUtility.SetDirty(component);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning(
                    $"{LogPrefix} 配置 VRCFury 速度平滑失败（com.vrcfury.vrcfury {InstalledVrcFuryVersion}，" +
                    $"不影响主体变形，只是 velocity 不做平滑）：{e.Message}");
                return false;
            }
        }

        private static void EnsureSocketSchemaValidated(Type socketType)
        {
            if (socketType == null || _validatedSocketSchemaType == socketType) return;
            _validatedSocketSchemaType = socketType;

            _socketPosMember = ResolveVector3Member(socketType, "position");
            _socketRotMember = ResolveVector3Member(socketType, "rotation");
            _socketAddLightField = socketType.GetField("addLight", InstanceFlags);

            if (_socketPosMember == null || _socketRotMember == null)
            {
                var missing = _socketPosMember == null && _socketRotMember == null
                    ? "'position', 'rotation'"
                    : (_socketPosMember == null ? "'position'" : "'rotation'");
                WarnOnce("socket-offset-schema:" + socketType.FullName,
                    $"VRCFury Schema 变更（com.vrcfury.vrcfury {InstalledVrcFuryVersion}）：" +
                    $"类型 '{socketType.FullName}' 缺少 Vector3 成员 {missing}，Socket 偏移将退回仅使用 Transform 姿态。");
            }
        }

        private static MemberInfo ResolveVector3Member(Type type, string name)
        {
            var field = type.GetField(name, InstanceFlags);
            if (field != null && field.FieldType == typeof(Vector3)) return field;

            var prop = type.GetProperty(name, InstanceFlags);
            if (prop != null && prop.PropertyType == typeof(Vector3) && prop.CanRead) return prop;

            return null;
        }

        private static bool TryReadVector3Member(object target, MemberInfo member, out Vector3 value)
        {
            value = Vector3.zero;
            if (target == null || member == null) return false;

            if (member is FieldInfo f)
            {
                value = (Vector3)f.GetValue(target);
                return true;
            }

            if (member is PropertyInfo p)
            {
                value = (Vector3)p.GetValue(target);
                return true;
            }

            return false;
        }

        private static string ReadInstalledPackageVersion(string packageJsonAssetPath)
        {
            try
            {
                var fullPath = Path.GetFullPath(packageJsonAssetPath);
                if (!File.Exists(fullPath)) return "not-installed";

                var text = File.ReadAllText(fullPath);
                var keyIdx = text.IndexOf("\"version\"", StringComparison.Ordinal);
                if (keyIdx < 0) return "unknown";
                var colonIdx = text.IndexOf(':', keyIdx);
                if (colonIdx < 0) return "unknown";
                var q1 = text.IndexOf('"', colonIdx + 1);
                if (q1 < 0) return "unknown";
                var q2 = text.IndexOf('"', q1 + 1);
                if (q2 <= q1) return "unknown";
                return text.Substring(q1 + 1, q2 - q1 - 1);
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        private static void WarnOnce(string key, string message)
        {
            if (WarnedKeys.Add(key))
            {
                Debug.LogWarning($"{LogPrefix} {message}");
            }
        }
    }
}
