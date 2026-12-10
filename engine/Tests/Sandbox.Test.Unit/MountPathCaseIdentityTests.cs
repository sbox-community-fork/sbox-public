using Sandbox.Mounting;
using System.Reflection;
using System.Threading.Tasks;
using ResourceLoader = Sandbox.Mounting.ResourceLoader;

[TestClass]
public class MountPathCaseIdentityTests
{
	sealed class TestMount : BaseGameMount
	{
		public override string Ident => "testgame";
		public override string Title => "Test Game";

		/// <summary>The file to register, set before the mount is indexed.</summary>
		public string SourcePath;

		/// <summary>The loader the mount registered, once it has been indexed.</summary>
		public TestLoader Loader;

		protected override void Initialize( InitializeContext context ) { }

		protected override Task Mount( MountContext context )
		{
			// Files are only accepted while the index is being built, so this is where a loader has to be
			// registered: one registered afterwards would outlive the mount and is shut down on the spot.
			Loader = new TestLoader();
			typeof( ResourceLoader ).GetMethod( "InitializeInternal", BindingFlags.Instance | BindingFlags.NonPublic )
				.Invoke( Loader, new object[] { ResourceType.Scene, SourcePath, this } );

			IsMounted = true;
			return Task.CompletedTask;
		}

		internal void Install() => IsInstalled = true;
	}

	sealed class TestLoader : ResourceLoader { }

	static TestLoader CreateLoader( string path, out TestMount mount )
	{
		mount = new TestMount { SourcePath = path };
		mount.Install();

		var mounted = (Task)typeof( BaseGameMount ).GetMethod( "MountInternal", BindingFlags.Instance | BindingFlags.NonPublic )
			.Invoke( mount, null );
		mounted.GetAwaiter().GetResult();

		// Nothing is indexed until something asks for it, and that is when Mount registers the file
		mount.GetByPath( $"mount://{mount.Ident}/{path}" );
		return mount.Loader;
	}

	[DataTestMethod]
	[DataRow( "Maps/Example.SCENE", "Maps/Example.SCENE" )]
	[DataRow( "Maps/Example.scene", "Maps/Example.scene" )]
	[DataRow( "/Maps\\Example/", "Maps/Example.scene" )]
	public void LoaderKeepsRelativeSpellingButCanonicalizesIdentity( string input, string relativePath )
	{
		var loader = CreateLoader( input, out var mount );

		Assert.AreEqual( relativePath, loader.RelativePath );
		Assert.AreEqual( "Example", loader.Name );
		Assert.AreEqual( "mount://testgame/maps/example.scene", loader.Path );
		Assert.AreSame( loader, mount.GetByPath( "mount://testgame/MAPS/EXAMPLE.SCENE" ) );
	}
}
