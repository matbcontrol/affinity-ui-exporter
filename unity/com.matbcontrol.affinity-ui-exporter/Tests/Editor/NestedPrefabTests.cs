using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>Groups with a [prefab] tag: "Reward 1" to "Reward 3" on DemoScreen and "Daily reward" on DemoPopup are instances of
    /// one prefab that "Reward 1" defines. The tests change the files like a new export would.</summary>
    public class NestedPrefabTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterNestedPrefabTests";

        [OneTimeTearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(TestRoot);

        // a copy of the sample in the project
        private sealed class Project
        {
            public readonly string folder;

            public Project(string name)
            {
                folder = Path.GetDirectoryName(AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot + "/" + name)).Replace('\\', '/');
            }

            public string ComponentPath => folder + "/Components/Reward.prefab";
            public GameObject Component => AssetDatabase.LoadAssetAtPath<GameObject>(ComponentPath);
            public GameObject Screen(string name) => AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/{name}.prefab");
            public List<object> Design(string screen) => J.Arr(MiniJson.Parse(File.ReadAllText($"{folder}/{screen}.affui")), "root");

            public void Reexport(string screen, Action<List<object>> change)
            {
                string path = $"{folder}/{screen}.affui";
                var json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(path));
                change(J.Arr(json, "root"));
                File.WriteAllText(path, ReimportTests.Json(json));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }

            // what a programmer does in prefab mode
            public void Edit(string prefab, Action<GameObject> change)
            {
                var root = PrefabUtility.LoadPrefabContents(prefab);
                change(root);
                PrefabUtility.SaveAsPrefabAsset(root, prefab);
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static GameObject Find(GameObject root, string name) => root.GetComponentsInChildren<Transform>(true).Single(t => t.name == name).gameObject;
        private static T Part<T>(GameObject reward, string name) where T : Component => Find(reward, name).GetComponent<T>();
        private static Dictionary<string, object> Entry(List<object> list, string name) => ReimportTests.Find(list, name);
        private static Dictionary<string, object> Child(Dictionary<string, object> group, string name) => ReimportTests.Find(J.Arr(group, "children"), name);

        private static bool IsInstance(GameObject go, GameObject asset) =>
            PrefabUtility.IsAnyPrefabInstanceRoot(go) && PrefabUtility.GetCorrespondingObjectFromSource(go) == asset;

        private static List<string> Overrides(GameObject instance, Object part) =>
            PrefabUtility.GetPropertyModifications(instance).Where(m => m.target == PrefabUtility.GetCorrespondingObjectFromSource(part)).Select(m => m.propertyPath).ToList();

        // ------------------------------------------------------------------ the sample

        [Test]
        public void TaggedGroups_AreInstancesOfOnePrefab_AcrossScreens()
        {
            var p = new Project("Instances");
            Assert.That(p.Component, Is.Not.Null);
            Assert.That(((RectTransform)p.Component.transform).sizeDelta, Is.EqualTo(new Vector2(250, 96)));
            foreach (string name in new[] { "Reward 1", "Reward 2", "Reward 3" }) Assert.That(IsInstance(Find(p.Screen("DemoScreen"), name), p.Component), name);
            Assert.That(IsInstance(Find(p.Screen("DemoPopup"), "Daily reward"), p.Component));
        }

        [Test]
        public void Instances_OverrideOnlyWhatDiffersInTheDesign()
        {
            var p = new Project("Overrides");
            var reward = Find(p.Screen("DemoScreen"), "Reward 2");
            Assert.That(Part<TextMeshProUGUI>(reward, "Reward amount").text, Is.EqualTo("12"));
            Assert.That(Part<TextMeshProUGUI>(p.Component, "Reward amount").text, Is.EqualTo("250"));
            Assert.That(Find(reward, "Reward check").activeSelf, Is.False, "hidden in this group");
            Assert.That(Find(p.Component, "Reward check").activeSelf, Is.True);

            Assert.That(Overrides(reward, Part<Image>(reward, "Reward background")), Is.Empty, "the same picture");
            Assert.That(Overrides(reward, Part<Image>(reward, "Reward icon")), Is.EqualTo(new[] { "m_Sprite" }), "another colour");
            Assert.That(Overrides(reward, Part<TextMeshProUGUI>(reward, "Reward amount")), Has.None.Contains("olor").And.None.Contains("ontSize"));
        }

        [Test]
        public void Elements_OfAnInstance_HaveTheirOwnIds()
        {
            var p = new Project("Ids");
            foreach (var (screen, group) in new[] { ("DemoScreen", "Reward 2"), ("DemoPopup", "Daily reward") })
            {
                var entry = Entry(p.Design(screen), group);
                var nodes = p.Screen(screen).GetComponentsInChildren<AffinityNode>(true);
                Assert.That(nodes.Single(n => n.id == J.Str(entry, "id")).name, Is.EqualTo(group));
                foreach (var child in J.Arr(entry, "children")) Assert.That(nodes.Single(n => n.id == J.Str(child, "id")).name, Is.EqualTo(J.Str(child, "name")));
            }
        }

        [Test]
        public void ImportingAgain_ChangesNoFile()
        {
            var p = new Project("Stable");
            string[] files = { p.ComponentPath, p.folder + "/DemoScreen.prefab", p.folder + "/DemoPopup.prefab" };
            var before = files.Select(File.ReadAllText).ToList();
            foreach (string screen in new[] { "DemoPopup", "DemoScreen" }) AssetDatabase.ImportAsset($"{p.folder}/{screen}.affui", ImportAssetOptions.ForceUpdate);
            Assert.That(files.Select(File.ReadAllText), Is.EqualTo(before));
        }

        // ------------------------------------------------------------------ the programmer's work

        [Test]
        public void WorkOnTheComponent_ReachesEveryInstance_AndSurvivesANewExport()
        {
            var p = new Project("Component");
            p.Edit(p.ComponentPath, root =>
            {
                var button = root.AddComponent<Button>();
                UnityEventTools.AddPersistentListener(button.onClick, button.Select);
                new GameObject("Programmer child", typeof(RectTransform)).transform.SetParent(Find(root, "Reward icon").transform, false);
            });
            p.Reexport("DemoScreen", root => Child(Entry(root, "Reward 1"), "Reward amount")["text"] = "300");
            foreach (var reward in new[] { p.Component, Find(p.Screen("DemoScreen"), "Reward 1"), Find(p.Screen("DemoScreen"), "Reward 3"), Find(p.Screen("DemoPopup"), "Daily reward") })
            {
                Assert.That(reward.GetComponent<Button>().onClick.GetPersistentEventCount(), Is.EqualTo(1), reward.name);
                Assert.That(Find(reward, "Reward icon").transform.Find("Programmer child"), Is.Not.Null, reward.name);
            }
        }

        [Test]
        public void OverridesInAVariantOfTheScreen_Survive()
        {
            var p = new Project("Variant");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(p.Screen("DemoScreen"));
            Part<TextMeshProUGUI>(Find(instance, "Reward 2"), "Reward amount").color = Color.cyan;
            Find(instance, "Reward 3").AddComponent<LayoutElement>();
            string path = p.folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, path);
            Object.DestroyImmediate(instance);
            p.Reexport("DemoScreen", root =>
            {
                Entry(root, "Reward 2")["name"] = "Second";
                Child(Entry(root, "Second"), "Reward amount")["text"] = "13";
                ((Dictionary<string, object>)J.Arr(Child(Entry(root, "Second"), "Reward amount"), "runs")[0])["text"] = "13";
            });
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var amount = Part<TextMeshProUGUI>(Find(variant, "Second"), "Reward amount");
            Assert.That(amount.color, Is.EqualTo(Color.cyan));
            Assert.That(amount.text, Is.EqualTo("13"));
            Assert.That(Find(variant, "Reward 3").GetComponent<LayoutElement>(), Is.Not.Null);
        }

        // ------------------------------------------------------------------ the designer's changes

        private static void SetSize(Dictionary<string, object> reward, double size) =>
            ((Dictionary<string, object>)J.Arr(Child(reward, "Reward amount"), "runs")[0])["size"] = size;

        [Test]
        public void ChangingTheGroupThatDefinesIt_LeavesTheOthersAsTheyAreDrawn()
        {
            var p = new Project("Main");
            p.Reexport("DemoScreen", root => SetSize(Entry(root, "Reward 1"), 20));
            Assert.That(Part<TextMeshProUGUI>(p.Component, "Reward amount").fontSize, Is.EqualTo(20f));
            Assert.That(Part<TextMeshProUGUI>(Find(p.Screen("DemoScreen"), "Reward 2"), "Reward amount").fontSize, Is.EqualTo(34f).Within(0.1f));
            Assert.That(Part<TextMeshProUGUI>(Find(p.Screen("DemoPopup"), "Daily reward"), "Reward amount").fontSize, Is.EqualTo(34f).Within(0.1f), "a screen that was not exported again");
            // and when the designer changes the others, too, they follow the prefab again
            p.Reexport("DemoScreen", root => SetSize(Entry(root, "Reward 2"), 20));
            var second = Find(p.Screen("DemoScreen"), "Reward 2");
            Assert.That(Part<TextMeshProUGUI>(second, "Reward amount").fontSize, Is.EqualTo(20f));
            Assert.That(Overrides(second, Part<TextMeshProUGUI>(second, "Reward amount")), Has.None.Contains("ontSize"));
        }

        [Test]
        public void DeletingTheGroupThatDefinesIt_KeepsThePrefab()
        {
            var p = new Project("Deleted");
            p.Edit(p.ComponentPath, root => Find(root, "Reward icon").AddComponent<LayoutElement>());
            string guid = AssetDatabase.AssetPathToGUID(p.ComponentPath);
            p.Reexport("DemoScreen", root =>
            {
                root.Remove(Entry(root, "Reward 1"));
                J.Obj(Entry(root, "Reward 2"), "prefab")["main"] = true;
            });
            Assert.That(AssetDatabase.AssetPathToGUID(p.ComponentPath), Is.EqualTo(guid));
            Assert.That(p.Component.GetComponent<AffinityNode>().id, Is.EqualTo(J.Str(Entry(p.Design("DemoScreen"), "Reward 2"), "id")));
            Assert.That(Find(p.Component, "Reward icon").GetComponent<LayoutElement>(), Is.Not.Null);
            Assert.That(Part<TextMeshProUGUI>(p.Component, "Reward amount").text, Is.EqualTo("12"));
            foreach (var reward in new[] { Find(p.Screen("DemoScreen"), "Reward 3"), Find(p.Screen("DemoPopup"), "Daily reward") }) Assert.That(IsInstance(reward, p.Component), reward.name);
            Assert.That(Part<TextMeshProUGUI>(Find(p.Screen("DemoPopup"), "Daily reward"), "Reward amount").text, Is.EqualTo("3 x"));
        }

        [Test]
        public void GroupWithOtherLayers_BecomesPlainObjects_UntilItFitsAgain()
        {
            var p = new Project("Structure");
            Dictionary<string, object> check = null;
            LogAssert.Expect(LogType.Warning, new Regex("\"Reward 3\" is not an instance of the prefab \"Reward\".*other layers"));
            p.Reexport("DemoScreen", root =>
            {
                check = Child(Entry(root, "Reward 3"), "Reward check");
                J.Arr(Entry(root, "Reward 3"), "children").Remove(check);
            });
            var reward = Find(p.Screen("DemoScreen"), "Reward 3");
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(reward), Is.False);
            Assert.That(reward.GetComponentsInChildren<AffinityNode>(true).Length, Is.EqualTo(4));
            Assert.That(Part<TextMeshProUGUI>(reward, "Reward amount").text, Is.EqualTo("1 x"));

            p.Reexport("DemoScreen", root => J.Arr(Entry(root, "Reward 3"), "children").Add(check));
            Assert.That(IsInstance(Find(p.Screen("DemoScreen"), "Reward 3"), p.Component));
        }

        [Test]
        public void AddingAndRemovingTheTag_SwitchesBetweenPlainObjectsAndInstances()
        {
            var p = new Project("Tag");
            Dictionary<string, object> tag = null;
            p.Reexport("DemoScreen", root =>
            {
                tag = J.Obj(Entry(root, "Reward 2"), "prefab");
                Entry(root, "Reward 2").Remove("prefab");
            });
            var plain = Find(p.Screen("DemoScreen"), "Reward 2");
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(plain), Is.False);
            Assert.That(Part<TextMeshProUGUI>(plain, "Reward amount").text, Is.EqualTo("12"));
            p.Reexport("DemoScreen", root => Entry(root, "Reward 2")["prefab"] = tag);
            Assert.That(IsInstance(Find(p.Screen("DemoScreen"), "Reward 2"), p.Component));
            Assert.That(p.Screen("DemoScreen").GetComponentsInChildren<AffinityNode>(true).Select(n => n.id), Is.Unique);
        }

        [Test]
        public void ComponentsInsideComponents()
        {
            var p = new Project("Nested");
            p.Reexport("DemoScreen", root =>
            {
                foreach (var (name, inner) in new[] { ("Row 1", "Reward 1"), ("Row 2", "Reward 2") })
                {
                    var reward = Entry(root, inner);
                    int index = root.IndexOf(reward);
                    root.Remove(reward);
                    root.Insert(index, new Dictionary<string, object>
                    {
                        { "kind", "group" }, { "id", "row-" + inner }, { "name", name }, { "rect", J.Obj(reward, "rect") }, { "opacity", 1.0 },
                        { "prefab", new Dictionary<string, object> { { "name", "Row" }, { "main", name == "Row 1" } } },
                        { "children", new List<object> { reward } },
                    });
                }
            });
            var row = AssetDatabase.LoadAssetAtPath<GameObject>(p.folder + "/Components/Row.prefab");
            Assert.That(IsInstance(Find(row, "Reward 1"), p.Component), "the prefab of the row contains an instance of the reward");
            var second = Find(p.Screen("DemoScreen"), "Row 2");
            Assert.That(IsInstance(second, row));
            var reward2 = Find(second, "Reward 2");
            Assert.That(Part<TextMeshProUGUI>(reward2, "Reward amount").text, Is.EqualTo("12"));
            Assert.That(Find(reward2, "Reward check").activeSelf, Is.False);
            Assert.That(reward2.GetComponent<AffinityNode>().id, Is.EqualTo(J.Str(Child(Entry(p.Design("DemoScreen"), "Row 2"), "Reward 2"), "id")));
        }

        [Test]
        public void ButtonsInComponents_KeepTheirStates()
        {
            var p = new Project("Buttons");
            // the sample's button becomes a component with a second instance whose pressed look is its disabled one
            p.Reexport("DemoScreen", root =>
            {
                var button = Entry(root, "Button");
                var copy = (Dictionary<string, object>)MiniJson.Parse(ReimportTests.Json(button));
                copy["name"] = "Button copy";
                foreach (Dictionary<string, object> e in J.Arr(copy, "children").Append(copy)) e["id"] = "copy-" + e["id"];
                J.Obj(copy, "button")["target"] = "copy-" + J.Obj(copy, "button")["target"];
                var states = J.Obj(Child(copy, "Button background"), "states");
                states["pressed"] = states["disabled"];
                button["prefab"] = new Dictionary<string, object> { { "name", "Play" }, { "main", true } };
                copy["prefab"] = new Dictionary<string, object> { { "name", "Play" }, { "main", false } };
                root.Add(copy);
            });
            var first = Find(p.Screen("DemoScreen"), "Button").GetComponent<Button>();
            var second = Find(p.Screen("DemoScreen"), "Button copy").GetComponent<Button>();
            Assert.That(second.targetGraphic, Is.SameAs(Find(second.gameObject, "Button background").GetComponent<Image>()), "its own background");
            Assert.That(second.spriteState.pressedSprite.rect, Is.EqualTo(first.spriteState.disabledSprite.rect));
            Assert.That(first.spriteState.pressedSprite.rect, Is.Not.EqualTo(second.spriteState.pressedSprite.rect));
            Assert.That(second.transition, Is.EqualTo(Selectable.Transition.SpriteSwap));
        }
    }
}
