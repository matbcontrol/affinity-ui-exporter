using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AffinityUIExporter.Editor
{
    public static class AffuiMenu
    {
        private const string TargetRoot = "Assets/AffinityUI";

        /// <summary>Copies an exported bundle folder (Desktop/AffinityExport/&lt;name&gt;) into Assets/AffinityUI/&lt;name&gt;.</summary>
        [MenuItem("Tools/Affinity UI Exporter/Import Bundle Folder...")]
        private static void ImportBundleFolder()
        {
            string start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AffinityExport");
            string source = EditorUtility.OpenFolderPanel("Affinity export folder", Directory.Exists(start) ? start : "", "");
            if (string.IsNullOrEmpty(source)) return;
            string target = CopyBundle(source, TargetRoot);
            if (target != null) Selection.activeObject = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(target)) ?? AssetDatabase.LoadMainAssetAtPath(target);
        }

        /// <summary>Copies the .affui file and its "_assets~" folder; returns the project path of the .affui.</summary>
        public static string CopyBundle(string sourceFolder, string targetRoot)
        {
            string[] bundles = Directory.GetFiles(sourceFolder, "*.affui");
            if (bundles.Length == 0)
            {
                Debug.LogError($"No .affui file in {sourceFolder}");
                return null;
            }
            string name = new DirectoryInfo(sourceFolder).Name;
            string targetFolder = Path.Combine(targetRoot, name).Replace('\\', '/');
            Directory.CreateDirectory(targetFolder);

            foreach (string dir in Directory.GetDirectories(sourceFolder, "*~"))
            {
                string dst = Path.Combine(targetFolder, Path.GetFileName(dir));
                if (Directory.Exists(dst)) Directory.Delete(dst, true);
                Directory.CreateDirectory(dst);
                foreach (string f in Directory.GetFiles(dir)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            }

            // copy the .affui last: its reimport reads the images
            string result = null;
            foreach (string b in bundles)
            {
                string dst = Path.Combine(targetFolder, Path.GetFileName(b)).Replace('\\', '/');
                File.Copy(b, dst, true);
                result = dst;
            }
            AssetDatabase.Refresh();
            if (result != null) AssetDatabase.ImportAsset(result, ImportAssetOptions.ForceUpdate);
            return result;
        }
    }
}
