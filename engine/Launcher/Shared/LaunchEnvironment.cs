using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Sandbox;

/// <summary>
/// The environment the engine needs on Linux, applied from inside the process instead of from
/// ampersand's apps/_common.sh before it. Same four values, same order of precedence, so a launch
/// through the launcher and a launch by hand behave alike.
/// <para>
/// The engine ships its own libHarfBuzzSharp.so while Qt5Gui is linked against the system
/// libharfbuzz.so.0, and the editor loads both. Preloading the engine's copy puts a single
/// implementation first in the global symbol scope - the ordering ampersand shipped, and the one
/// that also holds inside the Steam Runtime, which brings a different libharfbuzz of its own.
/// </para>
/// <para>
/// Only the xcb Qt platform plugin ships, so Qt has to pin to it; SDL pins to X11 to match, since
/// the editor's SDL windows are hosted in, and clicked through, its Qt widgets.
/// </para>
/// <para>
/// The casefold shim is the third one: the compiled content we download carries references baked on
/// a case-insensitive filesystem, so the native resource system asks for a spelling the extracted
/// tree does not have. It is built into the native folder by <c>build-casefold</c> and folded in
/// here; without it the citizen assets that matter most simply miss.
/// </para>
/// <para>
/// Set <c>SBOX_SKIP_LAUNCH_ENV</c> to keep the caller's environment as it is - for chasing a launch
/// problem without the re-exec in the way.
/// </para>
/// </summary>
internal static class LaunchEnvironment
{
	/// <summary>
	/// Set this to launch without the casefold shim - for telling a case problem apart from anything
	/// else. The shim only folds reads of paths the native engine could not open as spelled.
	/// </summary>
	const string SkipCasefoldVariable = "SBOX_SKIP_CASEFOLD";

	/// <summary>
	/// Prevents the re-exec. Only read by <see cref="ApplyToSelf"/>.
	/// </summary>
	const string SkipVariable = "SBOX_SKIP_LAUNCH_ENV";

	/// <summary>
	/// Left in the environment of a process that re-executed, so no descendant can ever do it again. The
	/// comparison below already settles after one re-exec; this is the guard that makes a mistake in it
	/// cost one extra exec instead of a process that respawns itself forever.
	/// </summary>
	const string AppliedVariable = "SBOX_LAUNCH_ENV_APPLIED";

	/// <summary>
	/// The variables this process would need, worked out from the environment it has now. Empty on
	/// anything but Linux.
	/// </summary>
	static List<(string Name, string Value)> Compose( string nativeDirectory )
	{
		var values = new List<(string, string)>( 4 );

		if ( !OperatingSystem.IsLinux() )
			return values;

		var native = Path.TrimEndingDirectorySeparator( Path.GetFullPath( nativeDirectory ) );

		// One LD_PRELOAD, first entry first. HarfBuzz has to come before everything so a single
		// implementation of its symbols wins (see the class comment), and the casefold shim answers for
		// content whose references were baked with another spelling. Two entries would overwrite each
		// other, since each is composed from the environment rather than from the one before it.
		var preloads = new List<string>( 2 );

		var harfbuzz = Path.Combine( native, "libHarfBuzzSharp.so" );
		if ( File.Exists( harfbuzz ) )
			preloads.Add( harfbuzz );

		var casefold = Path.Combine( native, "libcasefold.so" );
		if ( File.Exists( casefold ) && string.IsNullOrEmpty( Environment.GetEnvironmentVariable( SkipCasefoldVariable ) ) )
			preloads.Add( casefold );

		if ( preloads.Count > 0 )
			values.Add( ("LD_PRELOAD", Prepend( "LD_PRELOAD", [.. preloads] )) );

		if ( Directory.Exists( native ) )
			values.Add( ("LD_LIBRARY_PATH", Prepend( "LD_LIBRARY_PATH", native )) );

		// Wayland would make the window a native Wayland surface with no X press owner, which is what the
		// editor's Qt widgets and their SDL windows need - but only force it where there is an X server
		// to move to. A Wayland-only session has no xcb platform to give Qt either way.
		if ( !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( "DISPLAY" ) ) )
		{
			values.Add( ("QT_QPA_PLATFORM", "xcb") );
			values.Add( ("SDL_VIDEO_DRIVER", "x11") );
		}

		return values;
	}

	/// <summary>
	/// The variable with <paramref name="values"/> in front, in the order given, and no second copy of
	/// any of them, so composing twice gives the same answer - which is what tells
	/// <see cref="ApplyToSelf"/> there is nothing to do.
	/// </summary>
	static string Prepend( string name, params string[] values )
	{
		var existing = Environment.GetEnvironmentVariable( name );

		var kept = string.IsNullOrEmpty( existing )
			? new List<string>()
			: existing.Split( ':', StringSplitOptions.RemoveEmptyEntries )
				.Where( x => !values.Contains( x, StringComparer.Ordinal ) )
				.ToList();

		// Ours was all there was: both spellings of "just these" have to come out the same, or asking a second
		// time would look like a change and the process would re-execute itself forever
		if ( kept.Count == 0 )
			return string.Join( ':', values );

		return $"{string.Join( ':', values )}:{string.Join( ':', kept )}";
	}

	/// <summary>
	/// Adds the environment to a child before it starts. On anything but Linux this does nothing.
	/// </summary>
	public static void Apply( ProcessStartInfo start, string nativeDirectory )
	{
		foreach ( var (name, value) in Compose( nativeDirectory ) )
			start.Environment[name] = value;
	}

	/// <summary>
	/// Puts this process in that environment, re-executing it once when it isn't there yet. The
	/// loader reads LD_PRELOAD before any managed code runs, so handing the process to the kernel
	/// with the environment is the only way in. Anything this process spawns inherits it.
	/// </summary>
	/// <returns>
	/// False when the process carried on as it was: the environment was already right, or the
	/// reasons in the body say why it wasn't worth re-executing.
	/// </returns>
	public static bool ApplyToSelf( string nativeDirectory )
	{
		if ( !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( SkipVariable ) ) )
			return false;

		// Already re-executed once on the way here - this process is the one that got the environment
		if ( !string.IsNullOrEmpty( Environment.GetEnvironmentVariable( AppliedVariable ) ) )
			return false;

		// A debugger is watching this process. exec would end the session it is attached to.
		if ( Debugger.IsAttached )
			return false;

		var executable = Environment.ProcessPath;
		if ( string.IsNullOrEmpty( executable ) )
			return false;

		// Under "dotnet run" the path is the host and our arguments wouldn't survive being handed back
		if ( string.Equals( Path.GetFileNameWithoutExtension( executable ), "dotnet", StringComparison.OrdinalIgnoreCase ) )
			return false;

		var changes = Compose( nativeDirectory )
			.Where( x => !string.Equals( Environment.GetEnvironmentVariable( x.Name ), x.Value, StringComparison.Ordinal ) )
			.ToList();

		if ( changes.Count == 0 )
			return false;

		foreach ( var (name, value) in changes )
			Environment.SetEnvironmentVariable( name, value );

		Environment.SetEnvironmentVariable( AppliedVariable, "1" );

		// execv wants argv null terminated: the last element stays null
		var args = Environment.GetCommandLineArgs();
		var argv = new string[args.Length + 1];
		argv[0] = executable;
		Array.Copy( args, 1, argv, 1, args.Length - 1 );

		// execv alone isn't enough: the runtime keeps its own copy of the environment, so the values above
		// never reach libc's view of it and the next process would start without any of them. Hand the
		// environment over explicitly. Same null termination.
		var environment = Environment.GetEnvironmentVariables();
		var envp = new string[environment.Count + 1];
		var index = 0;

		foreach ( DictionaryEntry entry in environment )
			envp[index++] = $"{entry.Key}={entry.Value}";

		execve( executable, argv, envp );

		// Only returns if it failed. The environment is still set, so anything we spawn below gets it.
		Console.Error.WriteLine( $"Linux launch environment: couldn't re-exec {executable}: {Marshal.GetLastWin32Error()}" );
		return false;
	}

	[DllImport( "libc", SetLastError = true )]
	static extern int execve( string path, string[] argv, string[] envp );
}
