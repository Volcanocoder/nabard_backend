// منوی Haft Khan > Build battle check APK : یک برنامه‌ی کوچک جدا می‌سازد و همه‌چیز را به حالت قبل برمی‌گرداند.
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BattleCheckBuild
{
    const string Folder = "Assets/BattleCheckTemp", Data = "Assets/Editor/battle_check.json";

    [MenuItem("Haft Khan/Build battle check APK")]
    public static void Build()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        var back = EditorSceneManager.GetActiveScene().path;
        var id = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        var name = PlayerSettings.productName;
        try
        {
            Directory.CreateDirectory(Folder + "/Resources");
            File.Copy(Data, Folder + "/Resources/battle_check.json", true);
            AssetDatabase.Refresh();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            new GameObject("BattleCheck").AddComponent<Nabard.BattleCheck>();
            EditorSceneManager.SaveScene(scene, Folder + "/BattleCheck.unity");
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, id + ".battlecheck");
            PlayerSettings.productName = "Battle check";
            Directory.CreateDirectory("Builds");
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { Folder + "/BattleCheck.unity" }, locationPathName = "Builds/battle_check.apk", target = BuildTarget.Android, options = BuildOptions.None
            });
            Debug.Log("BATTLE_CHECK_APK " + report.summary.result);
            if (report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorUtility.RevealInFinder("Builds/battle_check.apk");
        }
        finally
        {
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, id);
            PlayerSettings.productName = name;
            if (!string.IsNullOrEmpty(back)) EditorSceneManager.OpenScene(back); else EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects);
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.SaveAssets();
        }
    }
}
