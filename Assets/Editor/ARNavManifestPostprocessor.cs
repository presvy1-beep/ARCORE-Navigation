using System.IO;
using System.Xml;
using UnityEditor.Android;

// ARNav uses horizontal planes, never depth. Unity ARCore's incremental manifest
// callback adds a required depth feature but does not remove an older one.
public sealed class ARNavManifestPostprocessor : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 9999;

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        string manifest = Path.Combine(path, "src", "main", "AndroidManifest.xml");
        var doc = new XmlDocument(); doc.Load(manifest);
        var manager = new XmlNamespaceManager(doc.NameTable);
        manager.AddNamespace("android", "http://schemas.android.com/apk/res/android");
        var feature = doc.SelectSingleNode("/manifest/uses-feature[@android:name='com.google.ar.core.depth']", manager);
        if (feature != null) feature.ParentNode.RemoveChild(feature);
        doc.Save(manifest);
    }
}
