using System;
using UnityEditor;
using UnityEngine;

public static class BuildPresent
{
    public static void Run()
    {
        const string shader = "Assets/Shaders/ResolutionTweakPresent.shader";
        var asset = AssetDatabase.LoadAssetAtPath<Shader>(shader);
        if (!asset || ShaderUtil.ShaderHasError(asset))
            throw new Exception("Failed to import " + shader);
        Build("windows", BuildTarget.StandaloneWindows64, shader);
        Build("linux", BuildTarget.StandaloneLinux64, shader);
    }

    private static void Build(string platform, BuildTarget target, string shader)
    {
        string output = "Bundles/" + platform;
        System.IO.Directory.CreateDirectory(output);
        var bundle = new AssetBundleBuild { assetBundleName = "present", assetNames = new[] { shader } };
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { bundle },
            BuildAssetBundleOptions.ForceRebuildAssetBundle, target);
        if (!manifest || manifest.GetAllAssetBundles().Length != 1)
            throw new Exception("Failed to build " + platform);
        Debug.Log("Built " + platform + " " + manifest.GetAssetBundleHash("present"));
    }
}
