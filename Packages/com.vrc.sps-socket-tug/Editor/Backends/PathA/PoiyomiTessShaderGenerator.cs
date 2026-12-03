using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathA
{
    /// <summary>
    /// Poiyomi 9.x / 10.x 同源硬件曲面细分适配器（同时支持解锁版与 Thry 锁定版着色器）。
    ///
    /// 原理（非破坏性 Pass 包装器模式）：
    ///  1. 通过 AssetDatabase.GetAssetPath(original.shader) 直接定位原着色器源文件
    ///     （锁定材质直接读取 ~500 KB 的锁定副本，编译只需数秒；解锁材质读取包内原文件）；
    ///  2. 以「源文件内容哈希 + 核心模板哈希 + 生成器版本」作为内容寻址缓存键，
    ///     生成到 Assets/Generated/SpsSocketTugCache/PoiyomiTess/&lt;hash&gt;/，重复构建 0 毫秒复用；
    ///  3. 仅在 Properties 注入 SPS 参数、移除 CustomEditor "Thry.ShaderEditor" 防止上传期被覆写，
    ///     并在每个含 `#pragma vertex vert` 且含 `VertexOut vert(appdata` 的 Pass 中替换顶点入口为
    ///     spsTugPoiTessVert/Hull/Domain 并引入 SpsTugPoiyomiTess.hlsl；
    ///  4. Domain 阶段完整保留模型原始法线，仅变形顶点位置后直接调用 Poiyomi 原生 vert(o)，
    ///     实现光照、MatCap、描边、AudioLink、阴影与原材质 100% 同源。
    /// </summary>
    internal static class PoiyomiTessShaderGenerator
    {
        public const string PackagePath = "Packages/com.vrc.sps-socket-tug";
        public const string CacheRoot = SpsTugConstants.GeneratedFolder + "/PoiyomiTess";
        private const string LegacyCacheRoot = SpsTugConstants.LegacyGeneratedFolder + "/PoiyomiTess";
        private const string ShaderPrefix = "Hidden/SpsSocketTug/PoiTess_";
        private const string TessIncludeDirective = "#include \"Packages/com.vrc.sps-socket-tug/Shaders/Templates/Poiyomi/SpsTugPoiyomiTess.hlsl\"";

        /// <summary>生成器逻辑版本：修改注入策略时递增，使旧缓存自动失效。</summary>
        private const string GeneratorVersion = "v2";

        /// <summary>清空当前与旧版本的 Poiyomi 细分着色器磁盘缓存。</summary>
        public static bool ClearCache()
        {
            var deleted = false;
            if (AssetDatabase.IsValidFolder(CacheRoot) && AssetDatabase.DeleteAsset(CacheRoot))
            {
                deleted = true;
            }

            if (AssetDatabase.IsValidFolder(LegacyCacheRoot) && AssetDatabase.DeleteAsset(LegacyCacheRoot))
            {
                deleted = true;
            }

            return deleted;
        }

        private static readonly Regex VertexVertRegex = new Regex(
            @"(?<indent>[ \t]*)#pragma[ \t]+vertex[ \t]+vert\b",
            RegexOptions.Compiled);

        private static readonly Regex CustomEditorRegex = new Regex(
            @"^[ \t]*CustomEditor[ \t]+""[^""]*""[ \t]*\r?$",
            RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>判断给定 Poiyomi 材质对应的源文件是否在磁盘上可读且可注入细分。</summary>
        public static bool CanAdapt(Material material)
        {
            if (material == null || material.shader == null) return false;
            if (!SpsTugShaderLibrary.IsPoiyomi(material.shader)) return false;
            return TryResolveShaderDiskPath(material.shader, out _);
        }

        /// <summary>工程内是否安装了 Poiyomi 或存在可用 Poiyomi 着色器模板。</summary>
        public static bool IsTemplateReady
        {
            get
            {
                try
                {
                    var root = PackageRoot();
                    return File.Exists(Path.Combine(root, "Shaders", "Templates", "Poiyomi", "SpsTugPoiyomiTess.hlsl"))
                           && File.Exists(Path.Combine(root, "Shaders", "Templates", "Poiyomi", "PoiyomiTessProperties.txt"));
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>为给定 Poiyomi 材质生成（或复用缓存的）同源细分着色器；失败返回 null 并给出中文原因。</summary>
        public static Shader GetOrCreate(Material original, out string error)
        {
            error = null;
            if (original == null || original.shader == null)
            {
                error = "材质或着色器为空";
                return null;
            }

            if (!IsTemplateReady)
            {
                error = "缺少 Poiyomi 细分注入模板（Shaders/Templates/Poiyomi/SpsTugPoiyomiTess.hlsl）";
                return null;
            }

            if (!TryResolveShaderDiskPath(original.shader, out var sourceFullPath))
            {
                error = "无法定位 Poiyomi 着色器「" + original.shader.name + "」的磁盘源文件";
                return null;
            }

            try
            {
                var sourceBytes = File.ReadAllBytes(sourceFullPath);
                var hash = ComputeHash(sourceBytes, TemplateStamp() + "|" + GeneratorVersion);
                var shaderName = ShaderPrefix + hash;

                var existing = Shader.Find(shaderName);
                if (existing != null)
                {
                    return existing;
                }

                var dirRel = CacheRoot + "/" + hash;
                var shaderRelPath = dirRel + "/Poiyomi_SpsTess_" + hash + ".shader";
                var shaderAbsPath = ToProjectAbsolute(shaderRelPath);

                if (!File.Exists(shaderAbsPath))
                {
                    var sourceText = Encoding.UTF8.GetString(sourceBytes);
                    var patched = PatchPoiyomiShader(sourceText, shaderName, out var patchedPassCount);
                    if (patchedPassCount == 0)
                    {
                        error = "在 Poiyomi 着色器「" + original.shader.name + "」中未找到可注入曲面的 Pass（需包含 #pragma vertex vert 与 VertexOut vert(appdata)）";
                        return null;
                    }

                    var dirAbs = Path.GetDirectoryName(shaderAbsPath);
                    if (!string.IsNullOrEmpty(dirAbs)) Directory.CreateDirectory(dirAbs);
                    File.WriteAllText(shaderAbsPath, patched, new UTF8Encoding(false));
                }

                AssetDatabase.ImportAsset(shaderRelPath, ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderRelPath) ?? Shader.Find(shaderName);
                if (shader == null)
                {
                    error = "生成的 Poiyomi 细分着色器导入失败（详见 Console 的 Shader 报错）";
                    return null;
                }

                if (ShaderUtil.ShaderHasError(shader))
                {
                    error = "生成的 Poiyomi 细分着色器存在编译错误（详见 Console 的 Shader 报错）";
                    return null;
                }

                return shader;
            }
            catch (Exception e)
            {
                error = "生成 Poiyomi 细分着色器时异常：" + e.Message;
                Debug.LogWarning("[SPS Socket Tug] " + error + "\n" + e);
                return null;
            }
        }

        // ==================================================================
        // 核心源码补丁器
        // ==================================================================

        internal static string PatchPoiyomiShader(string source, string newShaderName, out int patchedPassCount)
        {
            patchedPassCount = 0;
            if (string.IsNullOrEmpty(source)) throw new InvalidOperationException("Poiyomi 着色器源文本为空");

            // 1. 替换 Shader 名称声明
            var text = ReplaceFirstShaderDeclaration(source, newShaderName);

            // 2. 移除 CustomEditor "Thry.ShaderEditor"，避免上传期被 Thry 锁定器干扰或覆盖
            text = CustomEditorRegex.Replace(text, "// CustomEditor stripped by SPS Socket Tug");

            // 3. 在 Properties { 块开头注入 SPS Tug 所需属性
            text = InjectProperties(text);

            // 4. 逐个扫描 CGPROGRAM ... ENDCG 块，对符合条件的所有 Pass 注入 Hull/Domain 包装器
            var sb = new StringBuilder(text.Length + 4096);
            var cursor = 0;
            while (cursor < text.Length)
            {
                var cgStart = text.IndexOf("CGPROGRAM", cursor, StringComparison.Ordinal);
                if (cgStart < 0)
                {
                    sb.Append(text, cursor, text.Length - cursor);
                    break;
                }

                var cgEnd = text.IndexOf("ENDCG", cgStart + 9, StringComparison.Ordinal);
                if (cgEnd < 0)
                {
                    sb.Append(text, cursor, text.Length - cursor);
                    break;
                }

                // 拷贝 CGPROGRAM 之前的内容
                sb.Append(text, cursor, cgStart - cursor);

                var block = text.Substring(cgStart, cgEnd - cgStart);
                if (CanPatchPassBlock(block))
                {
                    var patchedBlock = PatchPassBlock(block);
                    sb.Append(patchedBlock);
                    patchedPassCount++;
                }
                else
                {
                    sb.Append(block);
                }

                sb.Append("ENDCG");
                cursor = cgEnd + 5;
            }

            return sb.ToString();
        }

        private static bool CanPatchPassBlock(string block)
        {
            // 已有曲面细分的 Pass 不重复注入
            if (block.IndexOf("#pragma hull", StringComparison.Ordinal) >= 0
                || block.IndexOf("#pragma domain", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            // 必须使用 Poiyomi 标准的 vert(appdata) -> VertexOut 签名
            if (!VertexVertRegex.IsMatch(block)) return false;
            if (block.IndexOf("VertexOut vert(appdata", StringComparison.Ordinal) < 0) return false;

            return true;
        }

        private static string PatchPassBlock(string block)
        {
            var replaced = VertexVertRegex.Replace(block, match =>
            {
                var indent = match.Groups["indent"].Value;
                return indent + "#pragma vertex spsTugPoiTessVert\n"
                       + indent + "#pragma hull spsTugPoiTessHull\n"
                       + indent + "#pragma domain spsTugPoiTessDomain";
            }, 1);

            // 确保目标版本为 5.0（Poiyomi 9.3/10.0 本来就是 5.0，此处做兜底）
            if (replaced.IndexOf("#pragma target 5.0", StringComparison.Ordinal) < 0)
            {
                replaced = replaced.Insert(9, "\n\t\t\t#pragma target 5.0\n");
            }

            // 在 ENDCG 之前引入自包含的同源细分包装器（此时 appdata / VertexOut / vert 均已声明完成）
            return replaced + "\n\t\t\t" + TessIncludeDirective + "\n\t\t\t";
        }

        private static string InjectProperties(string shaderText)
        {
            var props = ReadPackageTemplate("Shaders/Templates/Poiyomi/PoiyomiTessProperties.txt");
            var propsIndex = shaderText.IndexOf("Properties", StringComparison.Ordinal);
            if (propsIndex < 0) throw new InvalidOperationException("找不到 Properties 块");

            var braceIndex = shaderText.IndexOf('{', propsIndex);
            if (braceIndex < 0) throw new InvalidOperationException("Properties 块缺少 '{'");

            return shaderText.Insert(braceIndex + 1, "\n" + props);
        }

        private static string ReplaceFirstShaderDeclaration(string text, string newName)
        {
            var index = text.IndexOf("Shader \"", StringComparison.Ordinal);
            if (index < 0) throw new InvalidOperationException("找不到 Shader 名称声明");
            var end = text.IndexOf('"', index + 8);
            if (end < 0) throw new InvalidOperationException("Shader 声明格式异常");
            return text.Substring(0, index) + "Shader \"" + newName + "\"" + text.Substring(end + 1);
        }

        // ==================================================================
        // 路径与哈希助手
        // ==================================================================

        private static bool TryResolveShaderDiskPath(Shader shader, out string fullPath)
        {
            fullPath = null;
            if (shader == null) return false;

            var assetPath = AssetDatabase.GetAssetPath(shader);
            if (string.IsNullOrEmpty(assetPath)) return false;

            if (!assetPath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) return false;

            var resolved = ResolveAssetToDisk(assetPath);
            if (string.IsNullOrEmpty(resolved) || !File.Exists(resolved)) return false;

            fullPath = resolved;
            return true;
        }

        private static string ResolveAssetToDisk(string assetPath)
        {
            var normalized = assetPath.Replace('\\', '/');
            if (normalized.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(normalized);
                    if (info != null && !string.IsNullOrEmpty(info.resolvedPath))
                    {
                        var prefix = "Packages/" + info.name + "/";
                        if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            var rel = normalized.Substring(prefix.Length);
                            return Path.Combine(info.resolvedPath, rel.Replace('/', Path.DirectorySeparatorChar));
                        }
                    }
                }
                catch (Exception)
                {
                    // 退回工程相对路径
                }
            }

            return ToProjectAbsolute(normalized);
        }

        private static string PackageRoot()
        {
            try
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(PackagePath);
                if (info != null && !string.IsNullOrEmpty(info.resolvedPath)) return info.resolvedPath;
            }
            catch (Exception)
            {
                // 退回相对路径
            }

            return Path.GetFullPath(PackagePath);
        }

        private static string ReadPackageTemplate(string relativePath)
        {
            return File.ReadAllText(Path.Combine(PackageRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        private static string TemplateStamp()
        {
            var root = PackageRoot();
            var corePath = Path.Combine(root, "Shaders", "Includes", "SpsSocketTugCore.hlsl");
            var poiPath = Path.Combine(root, "Shaders", "Templates", "Poiyomi", "SpsTugPoiyomiTess.hlsl");
            var sb = new StringBuilder();
            using (var sha = SHA256.Create())
            {
                if (File.Exists(corePath))
                    sb.Append(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(corePath)), 0, 4).Replace("-", string.Empty));
                if (File.Exists(poiPath))
                    sb.Append(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(poiPath)), 0, 4).Replace("-", string.Empty));
            }
            return sb.ToString();
        }

        private static string ComputeHash(byte[] sourceBytes, string salt)
        {
            using (var sha = SHA256.Create())
            {
                var saltBytes = Encoding.UTF8.GetBytes(salt);
                var combined = new byte[sourceBytes.Length + saltBytes.Length];
                Buffer.BlockCopy(sourceBytes, 0, combined, 0, sourceBytes.Length);
                Buffer.BlockCopy(saltBytes, 0, combined, sourceBytes.Length, saltBytes.Length);
                var digest = sha.ComputeHash(combined);
                var sb = new StringBuilder(12);
                for (var i = 0; i < 6; i++) sb.Append(digest[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string ToProjectAbsolute(string assetPath)
        {
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
