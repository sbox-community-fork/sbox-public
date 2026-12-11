using System;
using System.IO;

namespace BorealisTests;

/// <summary>
/// The two containers a <c>.shader_c</c> can be: a Slang compile (<c>SLGC</c>, whose format is 7) and a vfx
/// resource (whose header version is 12). <see cref="Borealis.Source2.Shaders.ShaderLibrary.Add"/> is handed
/// both — a device's compile and an editor's project compile — and must not read one as the other. Reading an
/// SLGC as a resource is the whole of the "compiled, but doesn't load here: Resource header version 7, expected
/// 12" line: bytes 4-5 of an SLGC are its format, not a resource header version.
/// </summary>
[TestClass]
[DoNotParallelize]
public class ShaderCompileHandOffTests
{
	/// <summary>
	/// An <c>SLGC</c> archive's header as the offline compile writes it: magic, format 7, shader API level 1, an
	/// empty source envelope, then the payload's own format. Only the header is needed: the reader here decides
	/// on bytes 4-5 before it looks at anything else.
	/// </summary>
	static byte[] SlangCompile()
	{
		var compiled = new byte[24];
		"SLGC"u8.CopyTo( compiled );                    // SlangOutput's magic
		BitConverter.GetBytes( 7 ).CopyTo( compiled, 4 );   // SlangOutput.Format: what a resource reader calls the header version
		BitConverter.GetBytes( 1 ).CopyTo( compiled, 8 );   // shader API level
		BitConverter.GetBytes( 0 ).CopyTo( compiled, 12 );  // source envelope length
		BitConverter.GetBytes( 2 ).CopyTo( compiled, 16 );  // ShaderBinary.Format
		return compiled;
	}

	/// <summary>The guard <see cref="Borealis.Source2.Shaders.ShaderLibrary.Add"/> takes: an SLGC is a module, not a resource.</summary>
	[TestMethod]
	public void SlangCompileIsRecognised()
	{
		var compiled = SlangCompile();
		Assert.IsTrue( Borealis.Source2.Shaders.ShaderLibrary.IsSlangCompile( compiled ), "an SLGC archive is recognised from its bytes" );
		Assert.IsTrue( Borealis.Source2.Shaders.ShaderLibrary.IsSlangCompile( "SLGC"u8 ), "the four bytes alone are enough" );

		Assert.IsFalse( Borealis.Source2.Shaders.ShaderLibrary.IsSlangCompile( "SLC"u8 ), "a shorter prefix is not a compile" );
		Assert.IsFalse( Borealis.Source2.Shaders.ShaderLibrary.IsSlangCompile( ReadOnlySpan<byte>.Empty ), "no bytes is not a compile" );
		Assert.IsFalse( Borealis.Source2.Shaders.ShaderLibrary.IsSlangCompile( "VALV"u8 ), "another container's magic is not one" );
	}

	/// <summary>
	/// Why the guard exists, pinned: the vfx reader takes an SLGC's format 7 for a resource header version.
	/// If this ever stops failing, the guard may be redundant; until then, removing it re-opens task 59.
	/// </summary>
	[TestMethod]
	public void ResourceReaderRejectsSlangCompileWithTheVersionLine()
	{
		var compiled = SlangCompile();

		try
		{
			Borealis.Source2.Shaders.ShaderFile.Read( compiled );
			Assert.Fail( "the resource reader took an SLGC archive" );
		}
		catch ( InvalidDataException e )
		{
			StringAssert.Contains( e.Message, "version 7, expected 12" );
		}
	}

	/// <summary>
	/// The guard covers the export surfaces that hand compiles over: every caller of <c>Add</c> passes either a
	/// Slang compile or a vfx resource, and an SLGC must be refused before the reader sees it.
	/// </summary>
	[TestMethod]
	public void VfxResourceIsNotMistakenForASlangCompile()
	{
		// A resource header: header size, version 12, resource version, table offset, count
		var resource = new byte[16];
		BitConverter.GetBytes( 16u ).CopyTo( resource, 0 );
		BitConverter.GetBytes( (ushort)12 ).CopyTo( resource, 4 );
		BitConverter.GetBytes( (ushort)4 ).CopyTo( resource, 6 );
		BitConverter.GetBytes( 0 ).CopyTo( resource, 8 );
		BitConverter.GetBytes( 0 ).CopyTo( resource, 12 );

		Assert.IsFalse( Borealis.Source2.Shaders.ShaderLibrary.IsSlangCompile( resource ), "a vfx resource is left to the resource reader" );
	}
}
