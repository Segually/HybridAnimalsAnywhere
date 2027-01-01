using System.Runtime.InteropServices.JavaScript;

// Mods that need a restart ask Android to close the app. Here the page loads again instead. Tool/Program.cs adds the
// calls to this. Everything else about Android still does nothing.
public static partial class AppClosing
{
	static readonly IntPtr method = 1; // never a real one: the game's own Android functions only give 0 in a browser

	[JSImport("restart", "mods")] private static partial void Restart();

	public static IntPtr FindClosing(string name) => name is "finish" or "finishAffinity" or "finishAndRemoveTask" ? method : IntPtr.Zero;

	public static bool Close(IntPtr called)
	{
		if (called != method) return false;
		Restart();
		return true;
	}
}
