using System;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.PackageManager.UI;
using UnityEngine;
using UnityEngine.UI;

// Used by tools/unity-check.mjs in an otherwise empty project: installs the sample the way the Package Manager does and
// looks at the prefabs. Run in batchmode without -quit; both methods end the editor themselves.
public static class PackageCheck
{
    private const string PackageName = "com.matbcontrol.affinity-ui-exporter";

    // what a new user does first, without TextMesh Pro's resources in the project
    public static void ImportSample()
    {
        Finish(() =>
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForPackageName(PackageName);
            Debug.Log($"[check] {package.displayName} {package.version} from {package.source}");
            var sample = Sample.FindByPackage(PackageName, package.version).Single();
            if (!sample.Import(Sample.ImportOptions.OverridePreviousImports)) throw new Exception("the sample was not imported");
            Debug.Log("[check] sample in " + sample.importPath);
        });
    }

    // the same prefabs once the resources are there, without importing anything by hand
    public static void CheckSample()
    {
        Finish(() =>
        {
            var prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Samples" }).Select(AssetDatabase.GUIDToAssetPath).ToList();
            if (prefabs.Count != 3) throw new Exception($"{prefabs.Count} prefabs instead of two screens and one component");
            foreach (string path in prefabs)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var images = prefab.GetComponentsInChildren<Image>(true);
                var texts = prefab.GetComponentsInChildren<TextMeshProUGUI>(true);
                Debug.Log($"[check] {path}: {images.Length} images, {texts.Length} texts");
                if (images.Length == 0 || texts.Length == 0) throw new Exception("empty prefab");
                foreach (var t in prefab.GetComponentsInChildren<Transform>(true))
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) > 0) throw new Exception(t.name + ": missing script");
                foreach (var image in images)
                    if (image.sprite == null || image.material == null || !image.material.shader.isSupported) throw new Exception(image.name + ": no sprite or shader");
                foreach (var text in texts)
                    if (text.font == null) throw new Exception(text.name + ": no font");
            }
        });
    }

    // TextMesh Pro's essential resources, as its own window imports them
    public static void ImportTextMeshPro()
    {
        SessionState.SetBool(Waiting, true);
        AssetDatabase.ImportPackage(Path.GetFullPath("Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage"), false);
        WaitForTextMeshPro();
    }

    private const string Waiting = "PackageCheck.Waiting";

    // The import takes a few frames, and Unity may load the scripts again in between, which forgets the callback.
    [InitializeOnLoadMethod]
    private static void WaitForTextMeshPro()
    {
        if (!SessionState.GetBool(Waiting, false)) return;
        EditorApplication.update += () =>
        {
            if (!File.Exists("Assets/TextMesh Pro/Resources/TMP Settings.asset") || EditorApplication.isUpdating || EditorApplication.isCompiling) return;
            AssetDatabase.Refresh();
            EditorApplication.Exit(0);
        };
    }

    private static void Finish(Action action)
    {
        int code = 0;
        try
        {
            action();
        }
        catch (Exception e)
        {
            Debug.LogError("[check] FAILED " + e);
            code = 1;
        }
        EditorApplication.Exit(code);
    }
}
