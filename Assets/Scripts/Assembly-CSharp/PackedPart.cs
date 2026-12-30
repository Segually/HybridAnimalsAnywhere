#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

// The icon, texture or mesh inside a packed item. The original game stores these as thousands
// of separate values in every copy of the item. In the browser, the relay sends each different
// one only once, and all items that use it share this object. Everything that needs the
// original values, like saving, still gets them. See Server/src/parts.rs for the other side.
public class PackedPart
{
	public enum kind_t
	{
		icon = 0,
		texture = 1,
		mesh = 2
	}

	public const string MARKER = "\u0001HAPART";

	private static readonly string[][] counter_names = new string[3][]
	{
		new string[1] { "n_img_bts" },
		new string[1] { "n_tex_bts" },
		new string[4] { "n_mesh_verts", "n_mesh_tris", "n_mesh_normals", "n_mesh_uvs" }
	};

	private static readonly string[][] value_names = new string[3][]
	{
		new string[1] { "ib" },
		new string[1] { "Tb" },
		new string[9] { "mesh_vX", "mesh_vY", "mesh_vZ", "mesh_tri", "mesh_nX", "mesh_nY", "mesh_nZ", "mesh_uX", "mesh_uY" }
	};

	private static readonly Dictionary<string, WeakReference> loaded = new Dictionary<string, WeakReference>();

	public readonly kind_t kind;

	public readonly string id;

	// How many values this is in the original format.
	public readonly int count;

	// The PNG file, for icons and textures.
	public readonly byte[] image;

	private readonly int[] counters;

	private readonly int[][] values;

	private readonly int hash_code;

	[DllImport("__Internal")]
	private static extern int HA_PartsEnabled();

	[DllImport("__Internal")]
	private static extern int HA_PartKnown(string name);

	[DllImport("__Internal")]
	private static extern int HA_PartSize(string name);

	[DllImport("__Internal")]
	private static extern void HA_PartRead(string name, byte[] buffer);

	[DllImport("__Internal")]
	private static extern void HA_PartFailed();

	public static bool IsReference(string key)
	{
		return key == MARKER && HA_PartsEnabled() != 0;
	}

	// Reads the reference after a MARKER key. "replaced" is how many values it stands for.
	public static PackedPart Read(Packet incoming, out int replaced)
	{
		byte kind = incoming.GetByte();
		string id = incoming.GetKey();
		replaced = incoming.GetShort();
		PackedPart part = ((kind <= 2 && replaced > 0) ? Load((kind_t)kind, id) : null);
		if (part == null)
		{
			// Carrying on would leave a damaged item in the world.
			incoming.SetUnreadable();
			HA_PartFailed();
		}
		return part;
	}

	private static PackedPart Load(kind_t kind, string id)
	{
		// The same picture can be both an icon and a texture.
		string key = (int)kind + id;
		if (loaded.TryGetValue(key, out var reference) && reference.Target is PackedPart found)
		{
			return found;
		}
		int size = HA_PartSize(FileName(kind, id));
		if (size <= 0)
		{
			return null;
		}
		byte[] file = new byte[size];
		HA_PartRead(FileName(kind, id), file);
		PackedPart part = new PackedPart(kind, id, file);
		if (part.values == null)
		{
			return null;
		}
		loaded[key] = new WeakReference(part);
		return part;
	}

	private static string FileName(kind_t kind, string id)
	{
		return id + ((kind == kind_t.mesh) ? ".mesh" : ".png");
	}

	private PackedPart(kind_t kind, string id, byte[] file)
	{
		this.kind = kind;
		this.id = id;
		if (kind == kind_t.mesh)
		{
			counters = new int[4];
			int[][] list = new int[9][];
			int at = 20;
			if (file.Length < at || file[0] != 'H' || file[1] != 'A' || file[2] != 'M' || file[3] != '1')
			{
				return;
			}
			for (int i = 0; i < 4; i++)
			{
				counters[i] = BitConverter.ToInt32(file, 4 + i * 4);
			}
			for (int j = 0; j < 9; j++)
			{
				if (at + 4 > file.Length)
				{
					return;
				}
				int length = BitConverter.ToInt32(file, at);
				at += 4;
				if (length < 0 || length > file.Length - at)
				{
					return;
				}
				list[j] = new int[length];
				for (int k = 0; k < length; k++)
				{
					uint value = 0u;
					int shift = 0;
					byte next;
					do
					{
						if (at >= file.Length || shift > 28)
						{
							return;
						}
						next = file[at++];
						value |= (uint)(next & 0x7F) << shift;
						shift += 7;
					}
					while ((next & 0x80) != 0);
					list[j][k] = (int)(value >> 1) ^ -(int)(value & 1);
				}
			}
			values = list;
		}
		else
		{
			image = file;
			counters = new int[1] { file.Length };
			int[] list2 = new int[(file.Length + 3) / 4];
			Buffer.BlockCopy(file, 0, list2, 0, file.Length);
			values = new int[1][] { list2 };
		}
		int total = 0;
		int hash = 0;
		ForEach(delegate(string key, int value)
		{
			total++;
			hash += key.GetHashCode() + value.GetHashCode();
		});
		count = total;
		hash_code = hash;
	}

	// Adds up the same way as InventoryItem.GetHashCode.
	public override int GetHashCode()
	{
		return hash_code;
	}

	public bool IsKnownToRelay()
	{
		return HA_PartKnown(FileName(kind, id)) != 0;
	}

	public void PackReference(Packet outgoing)
	{
		outgoing.PutString(MARKER);
		outgoing.PutByte((byte)kind);
		outgoing.PutString(id);
		outgoing.PutShort((short)count);
	}

	// Goes through the original keys and values, in the order the game writes them.
	public void ForEach(Action<string, int> action)
	{
		string[] counter = counter_names[(int)kind];
		string[] value = value_names[(int)kind];
		int first = 0;
		for (int i = 0; i < counter.Length; i++)
		{
			if (counters[i] != 0)
			{
				action(counter[i], counters[i]);
			}
			// Meshes: X/Y/Z of each vertex, triangles, X/Y/Z of each normal, X/Y of each uv.
			int side_by_side = ((kind != kind_t.mesh || i == 1) ? 1 : ((i == 3) ? 2 : 3));
			int length = 0;
			for (int j = first; j < first + side_by_side; j++)
			{
				length = Math.Max(length, values[j].Length);
			}
			for (int k = 0; k < length; k++)
			{
				for (int l = first; l < first + side_by_side; l++)
				{
					if (Get(l, k) != 0)
					{
						action(value[l] + k, Get(l, k));
					}
				}
			}
			first += side_by_side;
		}
	}

	public static bool IsPartKey(string key)
	{
		for (int i = 0; i < 3; i++)
		{
			if (Array.IndexOf(counter_names[i], key) != -1)
			{
				return true;
			}
			foreach (string name in value_names[i])
			{
				if (key.Length > name.Length && key.StartsWith(name, StringComparison.Ordinal) && char.IsDigit(key[name.Length]))
				{
					return true;
				}
			}
		}
		return false;
	}

	public bool TryGet(string key, out int value)
	{
		value = 0;
		int counter = Array.IndexOf(counter_names[(int)kind], key);
		if (counter != -1)
		{
			value = counters[counter];
			return true;
		}
		string[] names = value_names[(int)kind];
		for (int i = 0; i < names.Length; i++)
		{
			if (key.StartsWith(names[i], StringComparison.Ordinal) && int.TryParse(key.Substring(names[i].Length), out var index))
			{
				value = Get(i, index);
				return true;
			}
		}
		return false;
	}

	private int Get(int list, int index)
	{
		return (index >= 0 && index < values[list].Length) ? values[list][index] : 0;
	}

	// The same as the mesh part of inventory_ctr.GenerateCustomModel.
	public void ReadMesh(List<Vector3> vertices, List<int> triangles, List<Vector3> normals, List<Vector2> uvs)
	{
		for (int i = 0; i < counters[0]; i++)
		{
			vertices.Add(new Vector3((float)Get(0, i) / 100f, (float)Get(1, i) / 100f, (float)Get(2, i) / 100f));
		}
		for (int j = 0; j < counters[1]; j++)
		{
			triangles.Add(Get(3, j));
		}
		for (int k = 0; k < counters[2]; k++)
		{
			normals.Add(new Vector3((float)Get(4, k) / 100f, (float)Get(5, k) / 100f, (float)Get(6, k) / 100f));
		}
		for (int l = 0; l < counters[3]; l++)
		{
			uvs.Add(new Vector2((float)Get(7, l) / 100f, (float)Get(8, l) / 100f));
		}
	}
}
#endif
