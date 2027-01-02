#if UNITY_WEBGL
using System.Collections.Generic;
using UnityEngine;

// The mesh, texture and material of a packed item's model. Unity doesn't free these together
// with the object that uses them, so every model that was shown stayed in memory. This lets
// objects with the same model share one, and frees it when the last of them is destroyed.
public class CustomModel : MonoBehaviour
{
	private class Shared
	{
		public string key;

		public Mesh mesh;

		public Texture2D texture;

		public Material material;

		public int users;
	}

	private static readonly Dictionary<int, Shared> models = new Dictionary<int, Shared>();

	private static readonly Dictionary<string, int> ids = new Dictionary<string, int>();

	private static int last_id;

	// Public so that Unity copies it when the object is copied.
	[HideInInspector]
	public int id;

	private bool counted;

	// Only does something for copies: others don't have an id yet.
	private void Awake()
	{
		Use(id);
	}

	public bool TryShare(string key)
	{
		if (key == null || !ids.TryGetValue(key, out var found))
		{
			return false;
		}
		Use(found);
		Show(models[found]);
		return true;
	}

	// The key is null if the model can't be shared.
	public void Create(string key, Mesh mesh, Texture2D texture, Material material)
	{
		Shared model = new Shared { key = key, mesh = mesh, texture = texture, material = material };
		models[++last_id] = model;
		if (key != null)
		{
			ids[key] = last_id;
		}
		Use(last_id);
		Show(model);
	}

	private void Use(int new_id)
	{
		if (!counted && models.TryGetValue(new_id, out var model))
		{
			id = new_id;
			counted = true;
			model.users++;
		}
	}

	private void Show(Shared model)
	{
		GetComponent<MeshFilter>().sharedMesh = model.mesh;
		GetComponent<MeshRenderer>().sharedMaterial = model.material;
	}

	private void OnDestroy()
	{
		if (!counted || !models.TryGetValue(id, out var model) || --model.users > 0)
		{
			return;
		}
		models.Remove(id);
		if (model.key != null)
		{
			ids.Remove(model.key);
		}
		Destroy(model.mesh);
		Destroy(model.texture);
		Destroy(model.material);
	}
}
#endif
