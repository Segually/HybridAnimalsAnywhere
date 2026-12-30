#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;

// Existing game code reads these assets synchronously. WebGL cannot wait for a
// download, but it can read synchronously from an asset bundle that is already
// loaded. So load only the bundles before opening the menu, and keep them loaded.
public static class WebGLSynchronousAssets
{
    private const string Folder = "Assets/SYNCHRONOUS/";

    // One small asset per bundle. Holding its handle keeps the bundle loaded.
    private static readonly List<AsyncOperationHandle> anchors = new List<AsyncOperationHandle>();
    private static AssetBundle[] bundles = new AssetBundle[0];

    public static bool IsReady { get; private set; }

    public static IEnumerator Preload()
    {
        if (IsReady)
            yield break;

        var initialization = Addressables.InitializeAsync(false);
        yield return initialization;
        if (initialization.Status != AsyncOperationStatus.Succeeded)
        {
            Debug.LogError("Unable to initialize WebGL game assets: " + initialization.OperationException);
            Addressables.Release(initialization);
            yield break;
        }
        Addressables.Release(initialization);

        var seenBundles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var locator in Addressables.ResourceLocators)
        {
            foreach (var key in locator.Keys)
            {
                var path = key as string;
                IList<IResourceLocation> locations;
                if (path == null || !path.StartsWith(Folder, StringComparison.Ordinal) ||
                    !locator.Locate(path, typeof(UnityEngine.Object), out locations))
                    continue;

                var newBundle = false;
                foreach (var dependency in locations[0].Dependencies)
                    newBundle |= seenBundles.Add(dependency.InternalId);
                if (newBundle)
                    anchors.Add(Addressables.LoadAssetAsync<UnityEngine.Object>(locations[0]));
            }
        }

        if (anchors.Count == 0)
        {
            Debug.LogError("The WebGL Addressables catalog contains no SYNCHRONOUS assets. Rebuild Addressables for WebGL.");
            yield break;
        }

        foreach (var anchor in anchors)
            while (!anchor.IsDone)
                yield return null;

        foreach (var anchor in anchors)
        {
            if (anchor.Status != AsyncOperationStatus.Succeeded)
            {
                Debug.LogError("Unable to load WebGL game assets: " + anchor.OperationException);
                foreach (var handle in anchors)
                    Addressables.Release(handle);
                anchors.Clear();
                yield break;
            }
        }

        bundles = AssetBundle.GetAllLoadedAssetBundles().ToArray();
        IsReady = true;
        Debug.Log("WebGL synchronous assets ready: " + seenBundles.Count + " bundles");
    }

    public static T Get<T>(string path) where T : UnityEngine.Object
    {
        path = path.Replace('\\', '/');
        foreach (var locator in Addressables.ResourceLocators)
        {
            IList<IResourceLocation> locations;
            if (!locator.Locate(path, typeof(T), out locations))
                continue;
            var name = locations[0].InternalId;
            foreach (var bundle in bundles)
                if (bundle.Contains(name))
                    return bundle.LoadAsset<T>(name);
        }
        return null;
    }
}
#endif
