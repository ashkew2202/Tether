// Adds the permissions the monitor link needs to the generated Android manifest:
// INTERNET (TCP), ACCESS_WIFI_STATE + CHANGE_WIFI_MULTICAST_STATE (receive the UDP pairing beacon).
using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace Tether.EditorTools
{
    public class TetherAndroidManifest : IPostGenerateGradleAndroidProject
    {
        public int callbackOrder => 10;

        static readonly string[] Permissions =
        {
            "android.permission.INTERNET",
            "android.permission.ACCESS_WIFI_STATE",
            "android.permission.CHANGE_WIFI_MULTICAST_STATE",
        };

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            const string ns = "http://schemas.android.com/apk/res/android";
            var file = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(file)) return;
            var doc = new XmlDocument();
            doc.Load(file);
            var root = doc.DocumentElement;
            foreach (var p in Permissions)
            {
                if (root.SelectSingleNode($"uses-permission[@*[local-name()='name']='{p}']") != null) continue;
                var el = doc.CreateElement("uses-permission");
                el.SetAttribute("name", ns, p);
                root.PrependChild(el);
            }
            doc.Save(file);
        }
    }
}
