using Sandbox.Rendering;

namespace Sandbox;

public sealed partial class WaterBody
{
	/// <summary>
	/// Divisor of the refraction capture's dimensions relative to the viewing camera, set by the
	/// water quality level. 1 is full resolution.
	/// </summary>
	[ConVar( "r.water.refraction.downsample", Min = 1, Max = 8, Help = "Water refraction resolution divisor (1: full, 2: half, 4: quarter)." )]
	internal static int RefractionDownsampleFactor { get; set; } = 1;

	/// <summary>
	/// Whether water draws the scene under it into its surface. Off, a body in view no longer renders the scene a second time.
	/// </summary>
	[ConVar( "r.water.refraction", Help = "Draw the scene under water into its surface (0: off, saves a second render of the scene)." )]
	internal static bool Refraction { get; set; } = true;

	/// <summary>
	/// The material this body's surface draws with while it captures refraction: a copy of its own, because the capture is
	/// written on the material every view (<see cref="RefractionCapture.DrawView"/>) and a material two bodies share would
	/// show one body's capture on the other. Null while nothing captures, where the surface draws its assigned material.
	/// </summary>
	internal Material RefractionMaterial
	{
		get
		{
			var source = ActiveMaterial;
			if ( source is null ) return null;
			if ( ReferenceEquals( source, _refractionMaterialOf ) ) return _refractionMaterial;

			// A copy this one replaces goes at the end of the frame, after the draws that still hold it
			_refractionMaterial?.ReleaseCopy();
			_refractionMaterial = source.CreateCopy();
			_refractionMaterialOf = source;
			return _refractionMaterial;
		}
	}

	Material _refractionMaterial;
	Material _refractionMaterialOf;

	/// <summary>
	/// Immutable to the drawing thread: the scene's preparation updates this after joining the previous draw.
	/// The command list keeps this instance, not the live component or its camera.
	/// </summary>
	sealed class RefractionCapture
	{
		readonly TagSet exclusions;
		readonly int viewHash;
		readonly Action draw;
		readonly Vector4[] waves = new Vector4[WaveBands];
		Vector3 origin;
		Rotation rotation;
		float height, steepness, waveTime;
		bool aboveVisible, belowVisible;
		int downsample;
		FogSetup? aboveFog;

		/// <summary>The material writes go on: this body's own copy, which carries nothing until it's written.</summary>
		Material material;

		// What the last write said. A write rebuilds the renderer's record of the material, and a bucket whose records churn
		// is drawn CPU-driven (GpuDriven's LeftCpuDriven), so a view that captured the same thing again writes nothing.
		Texture capturedTexture;
		Vector4 capturedViewport;
		bool capturedSceneFog, capturedEnabled;

		public RefractionCapture( string surfaceTag )
		{
			exclusions = new TagSet( [surfaceTag] );
			viewHash = HashCode.Combine( surfaceTag, nameof( RefractionCapture ) );
			draw = DrawView;
		}

		public Action Draw => draw;

		public void Update( WaterBody water )
		{
			var material = water.ActiveMaterial;
			aboveVisible = Refraction && MaterialOpacity( material, false ) < 1;
			belowVisible = Refraction && MaterialOpacity( material, true ) < 1;
			this.material = aboveVisible || belowVisible ? water.RefractionMaterial : null;
			if ( !aboveVisible && !belowVisible ) return;

			origin = water.SurfaceOrigin;
			rotation = water.WorldRotation;
			height = water.CaptureDisplacement;
			if ( height > 0 )
			{
				water.UpdateWaves();
				water._waves.AsSpan().CopyTo( waves );
				steepness = water.WaveSteepness;
				waveTime = water.WaveTime;
			}
			downsample = CaptureSizeFactor( RefractionDownsampleFactor );
			aboveFog = aboveVisible ? water.RefractionFog : null;
		}

		void DrawView()
		{
			var attributes = Graphics.Attributes;
			attributes.Set( "HasRefractionTexture", false );
			if ( (!aboveVisible && !belowVisible)
				|| !SceneRenderer.Current.TryGetCurrentView( out var view ) || view.Capture )
			{
				Clear();
				return;
			}

			var eye = rotation.Inverse * (view.Transform.Position - origin);
			var surface = height > 0 ? WaterWaveMath.Sample( eye, waves, height, steepness, waveTime, out _ ) : 0;
			bool below = surface > eye.z;
			if ( below ? !belowVisible : !aboveVisible )
			{
				Clear();
				return;
			}

			FogSetup? fog = below ? default( FogSetup ) : aboveFog;
			var setup = new ViewSetup
			{
				Transform = view.Transform,
				FieldOfView = view.FieldOfView,
				ZNear = view.ZNear,
				ZFar = view.ZFar,
				ProjectionMatrix = view.Projection,
				EnablePostprocessing = false,
				EnableUI = false,
				EnableDebugOverlays = false,
				ViewHash = viewHash,
				ClearColor = !below ? fog?.Color : null,
				Fog = fog,
				ExcludeTags = exclusions
			};

			// Use the view's projection as the base. Don't add oblique clipping to orthographic or near-surface views.
			if ( !view.Orthographic && MathF.Abs( eye.z ) > MathF.Max( 0.5f, height ) + view.ZNear * 2
				&& view.Size.x > 0 && view.Size.y > 0 )
			{
				var normal = below ? -rotation.Up : rotation.Up;
				var plane = new Plane( origin + normal * (height + 0.125f), -normal );
				var projection = view.Projection ?? Matrix.CreateProjection( view.ZNear, view.ZFar,
					view.FieldOfView, view.Size.x / view.Size.y, new Vector4( -1, -1, 1, 1 ) );
				var tx = view.Transform;
				setup.ProjectionMatrix = Matrix.CreateObliqueProjection( in tx, in plane, in projection );
				setup.ClipPlane = plane;
			}

			var (width, heightPixels) = RenderTarget.ScaleDownSize( view.Size, downsample );
			var target = RenderTarget.GetCaptureTemporary( width, heightPixels, ImageFormat.RGBA16161616F, ImageFormat.None, "Water refraction" );
			if ( !view.Camera.RenderToTexture( target.ColorTarget, null, setup, out var capture ) )
			{
				Clear();
				return;
			}

			// The flat route's module reads these draw attributes
			attributes.Set( "RefractionTexture", target.ColorTarget );
			attributes.Set( "RefractionViewport", capture.Viewport );
			attributes.Set( "RefractionHasSceneFog", fog is null );
			attributes.Set( "HasRefractionTexture", true );

			// The surface reads its material, not the draw attribute set: a draw attribute never reaches a surface's pixel
			// stage, so the capture is written on this body's own material, where its draw reads it.
			Write( target.ColorTarget, capture.Viewport, fog is null );
		}

		/// <summary>
		/// Write the capture on the material, field by field and only where it differs from the last write: each write
		/// rebuilds the renderer's record of the material, and a record that churns every view drops the water's bucket to
		/// CPU-driven (GpuDriven's LeftCpuDriven).
		/// </summary>
		void Write( Texture texture, Vector4 viewport, bool sceneFog )
		{
			if ( material is null ) return;
			if ( capturedTexture != texture )
			{
				material.Set( "RefractionCaptureTexture", texture );
				capturedTexture = texture;
			}

			if ( !capturedViewport.Equals( viewport ) )
			{
				material.Set( "RefractionCaptureViewport", viewport );
				capturedViewport = viewport;
			}

			if ( capturedSceneFog != sceneFog )
			{
				material.Set( "RefractionCaptureHasSceneFog", sceneFog );
				capturedSceneFog = sceneFog;
			}

			if ( !capturedEnabled )
			{
				material.Set( "RefractionCaptureEnabled", true );
				capturedEnabled = true;
			}
		}

		/// <summary>Say the material has no capture for this view, once, so the surface hides its bed rather than keep another view's.</summary>
		void Clear()
		{
			if ( material is null || !capturedEnabled ) return;
			material.Set( "RefractionCaptureEnabled", false );
			capturedEnabled = false;
		}
	}
}
