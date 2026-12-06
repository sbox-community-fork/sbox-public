using System.Diagnostics;
using System.Runtime.InteropServices;
using static Facepunch.Constants;

namespace Facepunch.Steps;

/// <summary>
/// Builds the casefold shim the Linux launches preload - see <c>engine/Support/casefold/casefold.c</c>.
/// It gives the native resource system a case-insensitive fallback for the compiled content we
/// download: those _c files were built on a case-insensitive filesystem, so the references inside
/// them keep a spelling the extracted tree doesn't have, and there are no sources to compile from.
/// <para>
/// A missing C compiler is a warning, not a failure: the engine starts without the shim, the
/// wrongly-cased resources just miss the way they did before it existed. A compiler that is there
/// and fails is a failure, because that means the shim silently didn't get built.
/// </para>
/// </summary>
internal class BuildCasefold
{
	const string SourceFile = "engine/Support/casefold/casefold.c";
	const string LibraryName = "libcasefold.so";

	internal ExitCode Run()
	{
		if ( !OperatingSystem.IsLinux() )
			return ExitCode.Success;

		var rootDir = Directory.GetCurrentDirectory();
		var source = Path.Combine( rootDir, SourceFile );

		if ( !File.Exists( source ) )
		{
			Log.Error( $"Error: casefold source not found at {source}" );
			return ExitCode.Failure;
		}

		var nativeDir = Path.Combine( rootDir, "game", "bin", NativeFolder() );
		var output = Path.Combine( nativeDir, LibraryName );

		if ( File.Exists( output ) && File.GetLastWriteTimeUtc( output ) >= File.GetLastWriteTimeUtc( source ) )
		{
			Log.Info( $"Casefold shim is up to date ({output})" );
			return ExitCode.Success;
		}

		var compiler = FindCompiler();
		if ( compiler is null )
		{
			Log.Warning( "No C compiler (cc, gcc, clang) on this host; building without the casefold shim. " +
				"Linux launches will miss content whose references are spelled differently on disk." );
			return ExitCode.Success;
		}

		// The natives are staged there by the artifact or native step; this writes beside them and
		// doesn't create the folder, so a build that never staged them says so
		if ( !Directory.Exists( nativeDir ) )
		{
			Log.Error( $"Error: {nativeDir} does not exist, so there is nowhere to put {LibraryName}. Build the natives or run the artifacts step first." );
			return ExitCode.Failure;
		}

		Log.Info( $"Compiling the casefold shim with {compiler}" );

		var built = Utility.RunProcess( compiler,
			$"-shared -fPIC -O2 -o \"{output}\" \"{source}\" -ldl",
			rootDir );

		if ( !built || !File.Exists( output ) )
		{
			Log.Error( $"Error: {compiler} did not produce {output}" );
			return ExitCode.Failure;
		}

		Log.Info( $"Casefold shim built: {output}" );
		return ExitCode.Success;
	}

	/// <summary>
	/// The folder the native libraries live in, spelled the way the engine's own platform name does.
	/// </summary>
	static string NativeFolder()
	{
		return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linuxsteamrtarm64" : "linuxsteamrt64";
	}

	/// <summary>
	/// The first C compiler on the host that answers, so a machine with only clang still gets a shim.
	/// </summary>
	static string FindCompiler()
	{
		foreach ( var candidate in new[] { "cc", "gcc", "clang" } )
		{
			if ( Answers( candidate ) )
				return candidate;
		}

		return null;
	}

	static bool Answers( string executable )
	{
		try
		{
			using var process = Process.Start( new ProcessStartInfo( executable, "-dumpversion" )
			{
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true
			} );

			if ( process is null )
				return false;

			if ( !process.WaitForExit( 5000 ) )
			{
				process.Kill( true );
				return false;
			}

			return process.ExitCode == 0;
		}
		catch ( Exception )
		{
			// Not on this host - that is all the probe is asking
			return false;
		}
	}
}
