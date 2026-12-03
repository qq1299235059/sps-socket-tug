using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Backends.PathA
{
    /// <summary>
    /// lilToon 同源曲面细分适配器。
    ///
    /// 原理（Domain → 原着色器 vert 的「包装器」模式）：
    ///  lilToon 2.x 自带完整的 DX11 细分变体（lts_tess*.shader + ltspass_tess_*.shader），
    ///  其 domain() 在插值完原始顶点属性后会调用自己的 vert(output)。
    ///  因此我们不需要重写 lilToon 的任何光照代码：只要在 domain 里、调用 vert 之前插一句
    ///  「按遮罩把 positionOS 拉出去」，法线/MatCap/描边/阴影/光照渐变全部由原 shader 原样接管，
    ///  从而做到与原材质 100% 同源的渲染结果。
    ///
    /// 实现方式（全程非破坏性、不修改 lilToon 包）：
    ///  1. 把 lilToon 的 Shader/Includes/*.hlsl 复制到内容寻址缓存目录；
    ///  2. 在缓存副本的 lil_tessellation.hlsl 里注入我们的形变调用；
    ///  3. 复制对应的 ltspass_tess_*.shader 与 lts_tess*.shader，重命名并改写 UsePass 指向缓存副本；
    ///  4. 生成后的 shader 由 Unity 同步导入，交给材质使用（材质本身仍是原材质的克隆，参数全保留）。
    /// </summary>
    internal static class LilToonTessShaderGenerator
    {
        public const string PackagePath = "Packages/com.vrc.sps-socket-tug";
        public const string LilToonPackagePath = "Packages/jp.lilxyzw.liltoon";
        public const string CacheRoot = SpsTugConstants.GeneratedFolder + "/LilToonTess";
        private const string LegacyCacheRoot = SpsTugConstants.LegacyGeneratedFolder + "/LilToonTess";
        private const string WrapperPrefix = "Hidden/SpsSocketTug/LilTess_";
        private const string PassPrefix = "Hidden/SpsSocketTug/LilTessPass_";
        private const string DeformIncludeName = "SpsTugLilToonDeform.hlsl";
        private const string DeformPackageIncludePath = "Packages/com.vrc.sps-socket-tug/Shaders/Templates/LilToon/SpsTugLilToonDeform.hlsl";

        /// <summary>生成器逻辑版本：修改生成逻辑时递增，使旧缓存自动失效。</summary>
        private const string GeneratorVersion = "v5";

        private static bool _staleCleaned;

        private static void EnsureStaleCachesCleaned()
        {
            if (_staleCleaned) return;
            _staleCleaned = true;
            CleanupStaleLilToonCachesIn(CacheRoot);
            CleanupStaleLilToonCachesIn(LegacyCacheRoot);
        }

        private static void CleanupStaleLilToonCachesIn(string rootAssetPath)
        {
            try
            {
                var cacheAbs = ToProjectAbsolute(rootAssetPath);
                if (!Directory.Exists(cacheAbs)) return;

                var deletedAny = false;
                foreach (var subDir in Directory.GetDirectories(cacheAbs))
                {
                    var localDeform = Path.Combine(subDir, DeformIncludeName);
                    if (!File.Exists(localDeform)) continue;

                    var content = File.ReadAllText(localDeform);
                    if (content.IndexOf("_ReleaseDepth", StringComparison.Ordinal) < 0)
                    {
                        var folderName = Path.GetFileName(subDir);
                        var relAssetPath = rootAssetPath + "/" + folderName;
                        if (AssetDatabase.DeleteAsset(relAssetPath))
                        {
                            deletedAny = true;
                        }
                    }
                }

                if (deletedAny)
                {
                    Debug.Log("[SPS Socket Tug] 已按需清理旧版本 lilToon 细分着色器缓存（升级至兼容格式）。");
                }
            }
            catch (Exception)
            {
                // 静默兜底，绝不干扰构建
            }
        }

        /// <summary>清空当前与旧版本的 lilToon 细分着色器磁盘缓存。</summary>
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

        private static bool _availabilityChecked;
        private static bool _available;
        private static string _lilToonRoot;
        private static string _version;

        public static bool IsAvailable
        {
            get
            {
                if (_availabilityChecked) return _available;
                _availabilityChecked = true;

                try
                {
                    _lilToonRoot = ResolvePackageRoot(LilToonPackagePath);
                    if (string.IsNullOrEmpty(_lilToonRoot)) return false;

                    var wrapper = Path.Combine(_lilToonRoot, "Shader", "lts_tess.shader");
                    var pass = Path.Combine(_lilToonRoot, "Shader", "ltspass_tess_opaque.shader");
                    var includes = Path.Combine(_lilToonRoot, "Shader", "Includes", "lil_tessellation.hlsl");
                    _available = File.Exists(wrapper) && File.Exists(pass) && File.Exists(includes);
                    _version = ReadPackageVersion(_lilToonRoot);
                    return _available;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[SPS Socket Tug] 检测 lilToon 失败：" + e.Message);
                    return false;
                }
            }
        }

        public static string LilToonVersion => _version ?? "unknown";

        /// <summary>为给定 lilToon 材质生成（或复用）同源细分 shader；失败返回 null 并给出中文原因。</summary>
        public static Shader GetOrCreate(Material original, out string error)
        {
            error = null;
            if (original == null || original.shader == null)
            {
                error = "材质为空";
                return null;
            }

            if (!IsAvailable)
            {
                error = "未找到 lilToon（需要 " + LilToonPackagePath + " 且包含 tessellation 变体）";
                return null;
            }

            try
            {
                EnsureStaleCachesCleaned();

                var wrapperFile = ResolveWrapperFile(original);
                if (wrapperFile == null)
                {
                    error = "无法为 lilToon 着色器「" + original.shader.name + "」找到匹配的细分变体";
                    return null;
                }

                var hash = ComputeHash(_version + "|" + wrapperFile + "|" + CoreShaderStamp() + "|" + GeneratorVersion);
                var shaderName = WrapperPrefix + hash;
                var existing = Shader.Find(shaderName);
                if (existing != null) return existing;

                var dir = CacheRoot + "/" + hash;
                var shaderPath = dir + "/" + Path.GetFileNameWithoutExtension(wrapperFile) + ".shader";
                BuildCache(dir, wrapperFile, hash);

                AssetDatabase.ImportAsset(shaderPath, ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath) ?? Shader.Find(shaderName);
                if (shader == null)
                {
                    error = "生成的细分着色器导入失败（详见 Console 的 Shader 报错）";
                    return null;
                }

                return shader;
            }
            catch (Exception e)
            {
                error = "生成 lilToon 细分着色器时异常：" + e.Message;
                Debug.LogWarning("[SPS Socket Tug] " + error + "\n" + e);
                return null;
            }
        }

        // ------------------------------------------------------------------
        // 变体选择
        // ------------------------------------------------------------------
        private static string ResolveWrapperFile(Material material)
        {
            var shaderDir = Path.Combine(_lilToonRoot, "Shader");
            var name = material.shader.name ?? string.Empty;

            var transparent = name.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0;
            var twoPass = name.IndexOf("TwoPass", StringComparison.OrdinalIgnoreCase) >= 0
                          || name.IndexOf("twotrans", StringComparison.OrdinalIgnoreCase) >= 0;
            var onePass = name.IndexOf("OnePass", StringComparison.OrdinalIgnoreCase) >= 0
                          || name.IndexOf("onetrans", StringComparison.OrdinalIgnoreCase) >= 0;
            var cutout = name.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0;

            var baseName = "lts_tess";
            if (twoPass) baseName = "lts_tess_twotrans";
            else if (onePass) baseName = "lts_tess_onetrans";
            else if (transparent) baseName = "lts_tess_trans";
            else if (cutout) baseName = "lts_tess_cutout";

            var candidates = new List<string>();
            if (name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                candidates.Add(baseName + "_o.shader");
                candidates.Add(baseName + ".shader");
            }
            else
            {
                candidates.Add(baseName + ".shader");
                candidates.Add(baseName + "_o.shader");
            }

            candidates.Add("lts_tess.shader");

            foreach (var candidate in candidates.Distinct())
            {
                if (File.Exists(Path.Combine(shaderDir, candidate))) return candidate;
            }

            return null;
        }

        // ------------------------------------------------------------------
        // 缓存生成
        // ------------------------------------------------------------------
        private static void BuildCache(string dirRelative, string wrapperFile, string hash)
        {
            var dirFull = ToProjectAbsolute(dirRelative);
            var includesFull = Path.Combine(dirFull, "Includes");

            Directory.CreateDirectory(dirFull);
            Directory.CreateDirectory(includesFull);

            // 1) 复制并补丁 Include 目录（递归：lilToon 的 Includes 下还有 "VRC Light Volumes/" 子目录）
            var srcIncludes = Path.Combine(_lilToonRoot, "Shader", "Includes");
            foreach (var file in Directory.GetFiles(srcIncludes, "*", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;

                var relative = file.Substring(srcIncludes.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var target = Path.Combine(includesFull, relative);
                var targetDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

                if (file.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".cginc", StringComparison.OrdinalIgnoreCase))
                {
                    var text = File.ReadAllText(file);
                    if (Path.GetFileName(file).Equals("lil_tessellation.hlsl", StringComparison.OrdinalIgnoreCase))
                    {
                        text = PatchTessellationInclude(text);
                    }

                    WriteUtf8(target, text);
                }
                else
                {
                    File.Copy(file, target, true);
                }
            }

            // 2) 直接引用包内 SpsTugLilToonDeform.hlsl，后续升级核心库时不再出现缓存副本字段不同步问题
            //    （保留 DeformPackageIncludePath 在 PatchTessellationInclude 中注入）

            // 3) 复制 pass shader，重命名并保留相对 include（Includes/ 就在同目录）
            var passSourceName = ResolvePassShaderName(wrapperFile);
            var passSourcePath = Path.Combine(_lilToonRoot, "Shader", passSourceName + ".shader");
            if (!File.Exists(passSourcePath))
            {
                throw new FileNotFoundException("找不到 lilToon 细分 Pass 着色器：" + passSourcePath);
            }

            var passText = File.ReadAllText(passSourcePath);
            passText = ReplaceFirstShaderDeclaration(passText, PassPrefix + hash + "_" + passSourceName);
            passText = ReplaceOnce(passText, "#define LIL_TESSELLATION", "#define LIL_TESSELLATION\n#define SPS_TUG_LILTOON 1");
            WriteUtf8(Path.Combine(dirFull, passSourceName + ".shader"), passText);

            // 4) 复制 wrapper，改写 UsePass 指向我们的 pass，并注入属性
            var wrapperSourcePath = Path.Combine(_lilToonRoot, "Shader", wrapperFile);
            var wrapperText = File.ReadAllText(wrapperSourcePath);
            var wrapperName = Path.GetFileNameWithoutExtension(wrapperFile);

            wrapperText = ReplaceFirstShaderDeclaration(wrapperText, WrapperPrefix + hash);
            wrapperText = wrapperText.Replace("UsePass \"Hidden/" + passSourceName + "/",
                "UsePass \"" + PassPrefix + hash + "_" + passSourceName + "/");
            wrapperText = InjectProperties(wrapperText);
            WriteUtf8(Path.Combine(dirFull, wrapperName + ".shader"), wrapperText);
        }

        private static string ResolvePassShaderName(string wrapperFile)
        {
            if (wrapperFile.IndexOf("trans", StringComparison.OrdinalIgnoreCase) >= 0) return "ltspass_tess_transparent";
            if (wrapperFile.IndexOf("cutout", StringComparison.OrdinalIgnoreCase) >= 0) return "ltspass_tess_cutout";
            return "ltspass_tess_opaque";
        }

        private static string PatchTessellationInclude(string text)
        {
            if (text.Contains("SPS_TUG_LILTOON"))
            {
                return text;
            }

            const string guard = "#define LIL_TESSELLATION_INCLUDED";
            if (!text.Contains(guard))
            {
                throw new InvalidOperationException("lil_tessellation.hlsl 结构与预期不符（缺少 include guard）");
            }

            text = ReplaceOnce(text, guard,
                guard + "\n#include \"" + DeformPackageIncludePath + "\" // SPS Socket Tug injected deform helper");

            const string returnMarker = "    return vert(output);";
            var index = text.LastIndexOf(returnMarker, StringComparison.Ordinal);
            if (index < 0)
            {
                throw new InvalidOperationException("lil_tessellation.hlsl 结构与预期不符（找不到 domain 的 return vert）");
            }

            var injected = new StringBuilder();
            injected.AppendLine("    // ---- SPS Socket Tug：交给原着色器 vert 之前，把微顶点沿遮罩权重拉出去 ----");
            injected.AppendLine("#if defined(SPS_TUG_LILTOON) && defined(LIL_APP_TEXCOORD0)");
            injected.AppendLine("    {");
            injected.AppendLine("        float4 spsMaskSample = tex2Dlod(_StretchMaskTex, float4(output.uv0.xy, 0.0, 0.0));");
            injected.AppendLine("        output.positionOS.xyz = SpsTugLilToonDeformOS(output.positionOS.xyz, spsMaskSample);");
            injected.AppendLine("    }");
            injected.AppendLine("#endif");

            return text.Insert(index, injected.ToString());
        }

        private static string InjectProperties(string wrapperText)
        {
            var props = ReadPackageTemplate("Shaders/Templates/LilToon/LilToonTessProperties.txt");

            // 注意：源文件是 CRLF 换行，这里按「找到 Properties 关键字后第一个 '{'」注入，避免换行差异。
            var propsIndex = wrapperText.IndexOf("Properties", StringComparison.Ordinal);
            if (propsIndex < 0)
            {
                throw new InvalidOperationException("lilToon wrapper 结构与预期不符（找不到 Properties 块）");
            }

            var braceIndex = wrapperText.IndexOf('{', propsIndex);
            if (braceIndex < 0)
            {
                throw new InvalidOperationException("lilToon wrapper 结构与预期不符（Properties 后没有 '{'）");
            }

            return wrapperText.Insert(braceIndex + 1, "\n" + props);
        }

        // ------------------------------------------------------------------
        // 工具
        // ------------------------------------------------------------------
        private static string ReplaceFirstShaderDeclaration(string text, string newName)
        {
            var index = text.IndexOf("Shader \"", StringComparison.Ordinal);
            if (index < 0) throw new InvalidOperationException("找不到 Shader 声明");
            var end = text.IndexOf('"', index + 8);
            if (end < 0) throw new InvalidOperationException("Shader 声明格式异常");
            return text.Substring(0, index) + "Shader \"" + newName + "\"" + text.Substring(end + 1);
        }

        private static string ReplaceOnce(string text, string oldValue, string newValue)
        {
            var index = text.IndexOf(oldValue, StringComparison.Ordinal);
            if (index < 0) return text;
            return text.Substring(0, index) + newValue + text.Substring(index + oldValue.Length);
        }

        private static void WriteUtf8(string path, string content)
        {
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static string PackageRoot()
        {
            return ResolvePackageRoot(PackagePath) ?? Path.GetFullPath(PackagePath);
        }

        private static string ReadPackageTemplate(string relativePath)
        {
            return File.ReadAllText(Path.Combine(PackageRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        private static string CoreShaderStamp()
        {
            var path = Path.Combine(PackageRoot(), "Shaders", "Includes", "SpsSocketTugCore.hlsl");
            if (!File.Exists(path)) return "nocore";
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(File.ReadAllBytes(path));
                return BitConverter.ToString(bytes, 0, 4).Replace("-", string.Empty);
            }
        }

        private static string ComputeHash(string seed)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(seed));
                var sb = new StringBuilder();
                for (var i = 0; i < 6; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string ToProjectAbsolute(string assetPath)
        {
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private static string ResolvePackageRoot(string packagePath)
        {
            try
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(packagePath);
                if (info != null && !string.IsNullOrEmpty(info.resolvedPath)) return info.resolvedPath;
            }
            catch (Exception)
            {
                // 忽略：退回文件系统探测
            }

            var direct = Path.GetFullPath(packagePath);
            return Directory.Exists(direct) ? direct : null;
        }

        private static string ReadPackageVersion(string root)
        {
            try
            {
                var pkg = Path.Combine(root, "package.json");
                if (!File.Exists(pkg)) return "unknown";
                var text = File.ReadAllText(pkg);
                var key = "\"version\"";
                var index = text.IndexOf(key, StringComparison.Ordinal);
                if (index < 0) return "unknown";
                var colon = text.IndexOf(':', index);
                var firstQuote = text.IndexOf('"', colon + 1);
                var secondQuote = text.IndexOf('"', firstQuote + 1);
                return text.Substring(firstQuote + 1, secondQuote - firstQuote - 1);
            }
            catch (Exception)
            {
                return "unknown";
            }
        }
    }
}
