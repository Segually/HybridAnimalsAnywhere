using System.Runtime.InteropServices.JavaScript;
using Fmod5Sharp;

// Sounds in mods' asset bundles are in the format of Android games, which browsers can't play.
public static partial class Mods
{
	// Ogg for most sounds, or WAV. Empty if it can't be changed.
	[JSExport]
	internal static byte[] ConvertSound(byte[] file)
	{
		try
		{
			if (FsbLoader.LoadFsbFromByteArray(file).Samples[0].RebuildAsStandardFileFormat(out byte[] sound, out _)) return sound;
			Log.LogWarning("A mod has a sound in a format that can't be played here.");
		}
		catch (Exception e) { Log.LogError($"A mod's sound could not be changed for browsers: {e}"); }
		return [];
	}
}
