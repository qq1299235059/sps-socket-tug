using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 一次跑完所有集成自检（供 CI / batchmode 使用）：
    ///   Smoke（路径 B 形态键）→ Conformal Subdivision → Path C 骨骼 → Path A 独立细分 → lilToon 同源细分。
    ///
    /// 用法：
    ///   Unity.exe -batchmode -projectPath &lt;工程&gt; \
    ///     -executeMethod Vrc.SpsSocketTug.Editor.Tests.SpsTugBatchRunner.RunAll -logFile &lt;log&gt;
    /// </summary>
    internal static class SpsTugBatchRunner
    {
        private const string LogPrefix = "[SPS Socket Tug][BatchRunner]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run All Integration Tests (batch)", priority = 206)]
#endif
        public static void RunAllFromMenu()
        {
            var allPassed = RunInternal(false);
            EditorUtility.DisplayDialog("SPS Socket Tug",
                allPassed ? "全部集成自检通过，详见 Console。" : "有集成自检失败，详见 Console。", "OK");
        }

        public static void RunAll()
        {
            var allPassed = RunInternal(true);
            EditorApplication.Exit(allPassed ? 0 : 1);
        }

        private static bool RunInternal(bool exitAfter)
        {
            var results = new List<string>();
            var allPassed = true;

            allPassed &= RunOne("Smoke (Path B BlendShapes)", () => SpsTugSmokeTest.RunStrict(), results);
            allPassed &= RunOne("Conformal Subdivision", () => SpsTugSubdivTest.RunStrict(), results);
            allPassed &= RunOne("Path C Bones + PhysBone", () => SpsTugPathCTest.RunStrict(), results);
            allPassed &= RunOne("Path A Standalone Tessellation", () => SpsTugPathATest.RunStrict(), results);
            allPassed &= RunOne("lilToon Same-Source Tessellation", () => SpsTugLilToonAdapterTest.RunStrict(), results);
            allPassed &= RunOne("Poiyomi Same-Source Tessellation", () => SpsTugPoiyomiAdapterTest.RunStrict(), results);
            allPassed &= RunOne("Mask Durability (Path A)", () => SpsTugMaskDurabilityTest.RunStrict(), results);
            allPassed &= RunOne("VRCFury Full Build (injection chain)", () => SpsTugVrcFuryBuildTest.RunStrict(), results);
            allPassed &= RunOne("Wrap & Radial Wheel (VRCFury)", () => SpsTugWrapTest.RunStrict(), results);

            var sb = new StringBuilder();
            sb.AppendLine(LogPrefix + (allPassed ? " ALL PASS" : " FAILURES PRESENT"));
            foreach (var line in results) sb.AppendLine(line);

            if (allPassed) Debug.Log(sb.ToString());
            else Debug.LogError(sb.ToString());

            return allPassed;
        }

        private static bool RunOne(string name, Func<bool> action, List<string> results)
        {
            try
            {
                var ok = action();
                results.Add((ok ? "  [PASS] " : "  [FAIL] ") + name);
                return ok;
            }
            catch (Exception e)
            {
                results.Add("  [FAIL] " + name + " — " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }
    }
}
