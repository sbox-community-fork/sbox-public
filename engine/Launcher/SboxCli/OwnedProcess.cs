using System.Diagnostics;
using System.Runtime.Versioning;

namespace Sandbox.Cli;

/// <summary>
/// Starts instances whose lifetime belongs to this CLI.
/// </summary>
internal static class OwnedProcess
{
	/// <summary>
	/// Start an instance that the OS kills when this CLI exits, however it exits.
	/// KillOnParentExit is a job object on Windows and PR_SET_PDEATHSIG on Linux (both .NET 11),
	/// so the launch is the same on either.
	/// </summary>
	internal static Process Start( string executable, string directory, IReadOnlyList<string> arguments )
	{
		if ( OperatingSystem.IsWindows() || OperatingSystem.IsLinux() )
			return StartOwned( executable, directory, arguments );

		throw new PlatformNotSupportedException( "Launching owned instances requires Windows or Linux. Use --connect for an existing instance." );
	}

	[SupportedOSPlatform( "windows" )]
	[SupportedOSPlatform( "linux" )]
	static Process StartOwned( string executable, string directory, IReadOnlyList<string> arguments )
	{
		// The child inherits no handles and gets NUL for stdio: engine output must never corrupt
		// the MCP stream or keep the client's pipe open after this bridge exits. Logs stay on disk.
		using var nul = File.OpenNullHandle();
		var info = new ProcessStartInfo( executable )
		{
			WorkingDirectory = directory,
			KillOnParentExit = true,
			CreateNoWindow = true,
			UseShellExecute = false,
			InheritedHandles = [],
			StandardInputHandle = nul,
			StandardOutputHandle = nul,
			StandardErrorHandle = nul,
		};

		foreach ( var argument in arguments )
			info.ArgumentList.Add( argument );

		return Process.Start( info );
	}
}
