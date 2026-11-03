using Sandbox.Engine;
using System;
using System.Runtime.InteropServices;

namespace Editor;

/// <summary>
/// Managed XTEST edge-snap assist for XWayland: re-issues a cursor warp's
/// destination as fake device motion so it lands mid-drag (plain warps don't
/// under the Wayland implicit grab). Explicit calls at the managed warp sites,
/// no interposition, no X roundtrips. No-op off Linux; latches unavailable
/// without libXtst. Public only for the tools addons assembly.
/// </summary>
public static class X11TestAssist
{
	/// <summary>
	/// Shortest interval between injections for one drag - one frame at 60Hz.
	/// <para>
	/// This bounds the request rate and nothing else, because the callers already retry on their own:
	/// while the pointer is outside the viewport the wrap asks again every frame. A warp dropped by a
	/// held button leaves the pointer stuck at the edge of the screen, and a coarse cooldown here is
	/// exactly that much of the drag with no movement reaching the camera. It used to be 500ms: half
	/// a second, thirty frames, of a drag that had silently stopped steering because the pointer ran
	/// out of screen on the first flick.
	/// </para>
	/// <para>
	/// Re-injecting at a destination a warp already landed on costs one no-op motion, so retrying on
	/// the frame after a retry is safe - and it has to be blind, since a refused warp reports no
	/// error for the client to key a retry off.
	/// </para>
	/// </summary>
	const long CooldownMs = 16;

	[DllImport( "libX11.so.6", EntryPoint = "XDefaultScreen" )]
	static extern int XDefaultScreen( IntPtr display );

	[DllImport( "libXtst.so.6", EntryPoint = "XTestFakeMotionEvent" )]
	static extern int XTestFakeMotionEvent( IntPtr display, int screen, int x, int y, ulong delay );

	static long _lastFireMs;
	static bool _unavailable;

	/// <summary>
	/// <see cref="Fire"/> for a destination in native (unscaled) screen coordinates - the space
	/// <see cref="Application.UnscaledCursorPosition"/> speaks, and the one a warp site that pins the
	/// pointer to a remembered absolute position already holds.
	/// </summary>
	public static void FireAtNative( Widget widget, Vector2 destination )
	{
		if ( widget is null ) return;
		if ( !OperatingSystem.IsLinux() ) return;

		Fire( widget, widget.FromScreen( destination / widget.DpiScale ) );
	}

	/// <summary>
	/// Fire XTEST motion at the warp destination. Call after issuing the Qt warp;
	/// no-op unless buttons are held, past cooldown, and XTEST is available.
	/// </summary>
	public static void Fire( Widget widget, Vector2 local )
	{
		if ( !OperatingSystem.IsLinux() ) return;
		if ( widget is null ) return;

		// Nothing holds the pointer between drags, so plain warps land and need no help. Clear the
		// throttle on the way out: otherwise the first correction of the next drag inherits
		// whatever was left of the previous one's cooldown, which is exactly the moment a drag is
		// most likely to be moving fast enough to need it.
		if ( Application.MouseButtons == MouseButtons.None )
		{
			_lastFireMs = 0;
			return;
		}

		var now = Environment.TickCount64;
		if ( now - _lastFireMs < CooldownMs ) return;
		if ( _unavailable ) return;

		try
		{
			if ( !X11InputRegion.TryGetDisplay( out var display ) ) return;

			// Root pixels: Qt global mapping scaled by the widget's pixel ratio.
			var global = widget.ToScreen( local );
			var scale = widget.DpiScale;
			var x = (int)(global.x * scale);
			var y = (int)(global.y * scale);

			_lastFireMs = now;
			XTestFakeMotionEvent( display, XDefaultScreen( display ), x, y, 0 );
			X11InputRegion.XFlush( display );

			// Once per destination, not once per injection: at a frame's rate this would otherwise
			// print tens of identical lines a second and bury the trace it exists to provide.
			InputDebug.OnChange( "gamemode", "xtest-assist", $"xtest-assist to=({x},{y})" );
		}
		catch ( DllNotFoundException )
		{
			_unavailable = true;
		}
		catch ( EntryPointNotFoundException )
		{
			_unavailable = true;
		}
	}
}
