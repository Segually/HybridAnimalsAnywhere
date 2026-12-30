using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

public class Packet
{
	private byte[] incoming_data;

	private List<byte> outgoing_data;

	private int read_iterator;

	private bool unreadable;

	public Packet(byte[] incoming_data)
	{
		this.incoming_data = incoming_data;
	}

	public Packet()
	{
		outgoing_data = new List<byte>();
	}

	public void PutByte(byte B)
	{
		outgoing_data.Add(B);
	}

	public void PutShort(short S)
	{
		byte[] bytes = BitConverter.GetBytes(S);
		outgoing_data.Add(bytes[0]);
		outgoing_data.Add(bytes[1]);
	}

	public void PutShort(float f)
	{
		PutShort((short)f);
	}

	public void PutString(string str)
	{
		byte[] bytes = Encoding.Unicode.GetBytes(Startup.StringNullOrEmpty(str) ? "" : str);
		byte[] bytes2 = BitConverter.GetBytes(bytes.Length);
		outgoing_data.Add(bytes2[0]);
		outgoing_data.Add(bytes2[1]);
		for (int i = 0; i < bytes.Length; i++)
		{
			outgoing_data.Add(bytes[i]);
		}
	}

	public void PutLong(int i)
	{
		byte[] bytes = BitConverter.GetBytes(i);
		outgoing_data.Add(bytes[0]);
		outgoing_data.Add(bytes[1]);
		outgoing_data.Add(bytes[2]);
		outgoing_data.Add(bytes[3]);
	}

	// The next byte, without moving past it. 0 if there is none.
	public byte PeekByte()
	{
		return (byte)(unreadable || incoming_data == null || read_iterator >= incoming_data.Length ? 0 : incoming_data[read_iterator]);
	}

	public byte GetByte()
	{
#if UNITY_WEBGL && !UNITY_EDITOR
		if (!CanRead(1))
		{
			return 0;
		}
		byte result = incoming_data[read_iterator];
		read_iterator += 1;
		return result;
#else
		if (unreadable)
		{
			return 0;
		}
		try
		{
			byte result = incoming_data[read_iterator];
			read_iterator++;
			return result;
		}
		catch (Exception ex)
		{
			unreadable = true;
			Debug.Log("<color=#ff0000>PACKET ERROR </color> ... " + ex);
			return 0;
		}
#endif
	}

	public short GetShort()
	{
#if UNITY_WEBGL && !UNITY_EDITOR
		if (!CanRead(2))
		{
			return 0;
		}
		short result = BitConverter.ToInt16(incoming_data, read_iterator);
		read_iterator += 2;
		return result;
#else
		if (unreadable)
		{
			return 0;
		}
		try
		{
			short result = BitConverter.ToInt16(incoming_data, read_iterator);
			read_iterator += 2;
			return result;
		}
		catch (Exception ex)
		{
			unreadable = true;
			Debug.Log("<color=#ff0000>PACKET ERROR </color> ... " + ex);
			return 0;
		}
#endif
	}

	public string GetString()
	{
#if UNITY_WEBGL && !UNITY_EDITOR
		int length = GetShort();
		if (!CanRead(length))
		{
			return "";
		}
		string result = Encoding.Unicode.GetString(incoming_data, read_iterator, length);
		read_iterator += length;
		return result;
#else
		string result = "";
		if (unreadable)
		{
			return result;
		}
		try
		{
			short num = BitConverter.ToInt16(incoming_data, read_iterator);
			read_iterator += 2;
			byte[] array = new byte[num];
			for (int i = 0; i < num; i++)
			{
				array[i] = incoming_data[read_iterator];
				read_iterator++;
			}
			result = Encoding.Unicode.GetString(array);
			return result;
		}
		catch (Exception ex)
		{
			unreadable = true;
			Debug.Log("<color=#ff0000>PACKET ERROR </color> ... " + ex);
			return result;
		}
#endif
	}

	public int GetLong()
	{
#if UNITY_WEBGL && !UNITY_EDITOR
		if (!CanRead(4))
		{
			return 0;
		}
		int result = BitConverter.ToInt32(incoming_data, read_iterator);
		read_iterator += 4;
		return result;
#else
		if (unreadable)
		{
			return 0;
		}
		try
		{
			int result = BitConverter.ToInt32(incoming_data, read_iterator);
			read_iterator += 4;
			return result;
		}
		catch (Exception ex)
		{
			unreadable = true;
			Debug.Log("<color=#ff0000>PACKET ERROR </color> ... " + ex);
			return 0;
		}
#endif
	}

#if UNITY_WEBGL && !UNITY_EDITOR
	private static readonly string[] known_keys = new string[1 << 17];

	// Same as GetString, but reuses the string if the same key was read before. Items that
	// carry their own mesh and texture have thousands of keys, and they are always the same.
	public string GetKey()
	{
		int start = read_iterator;
		int length = GetShort();
		if (!CanRead(length))
		{
			return "";
		}
		uint hash = 2166136261u;
		for (int i = 0; i < length; i++)
		{
			hash = (hash ^ incoming_data[read_iterator + i]) * 16777619u;
		}
		int slot = (int)((hash ^ (hash >> 15)) & (uint)(known_keys.Length - 1));
		string known = known_keys[slot];
		if (known != null && known.Length * 2 == length)
		{
			int i = 0;
			while (i < known.Length && known[i] == (char)(incoming_data[read_iterator + i * 2] | (incoming_data[read_iterator + i * 2 + 1] << 8)))
			{
				i++;
			}
			if (i == known.Length)
			{
				read_iterator += length;
				return known;
			}
		}
		read_iterator = start;
		return known_keys[slot] = GetString();
	}

	public void SetUnreadable()
	{
		unreadable = true;
	}

	// Exceptions can't be caught in the browser build, so check before reading.
	private bool CanRead(int length)
	{
		if (unreadable)
		{
			return false;
		}
		if (length < 0 || length > incoming_data.Length - read_iterator)
		{
			unreadable = true;
			Debug.Log("<color=#ff0000>PACKET ERROR </color> ... read past the end");
			return false;
		}
		return true;
	}

#endif
	public byte[] ToByteArray()
	{
		return outgoing_data.ToArray();
	}
}
