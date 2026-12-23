#version {VERSION}
#ifdef GL_ES
precision mediump float;
#endif

uniform sampler2D Palette, DiffuseTexture;
uniform vec2 PaletteRows;
uniform vec2 VplRows;

uniform vec4 LightDirection;
uniform vec3 AmbientLight, DiffuseLight;

#if __VERSION__ == 120
varying vec4 vTexCoord;
varying vec4 vChannelMask;
varying vec4 vNormalsMask;
#else
in vec4 vTexCoord;
in vec4 vChannelMask;
in vec4 vNormalsMask;
out vec4 fragColor;
#endif

void main()
{
	#if __VERSION__ == 120
	vec4 x = texture2D(DiffuseTexture, vTexCoord.st);
	float index = dot(x, vChannelMask);

	// VplRows.y > 0: Red Alert 2 shade table. The voxel normal picks one of the 32
	// prebaked shade rows, which already holds the colour for that shade;
	// VplRows = (row of shade 0, distance between shade rows). The alpha of the
	// sampled colour is the palette index the table mapped the voxel to.
	//
	// The shadow pass renders the same model again with DiffuseLight = 0 and the flat
	// shadow palette: it must keep the stock flat path, or the table would paint the
	// model's own colours into the shadow sprite.
	if (VplRows.y > 0.0 && dot(DiffuseLight, vec3(1.0)) > 0.0)
	{
		vec4 y = texture2D(DiffuseTexture, vTexCoord.pq);
		vec4 normal = (2.0 * texture2D(Palette, vec2(dot(y, vNormalsMask), PaletteRows.y)) - 1.0);
		// Low shade rows darken the palette entry and high rows brighten it (checked against
		// unittem.pal: index 40 maps to 47 at row 2 and to 33 at row 14), so a face pointing
		// into the light takes the high rows - the sign is added, not subtracted.
		float shade = clamp(floor(8.5 + 6.0 * dot(normal, LightDirection)), 0.0, 31.0);
		float shadeRow = VplRows.x + (shade + 0.5) * VplRows.y;

		// Alpha 0 means the empty voxel (the slice planes sample those along every face),
		// which must stay invisible; the house range takes the actor's own remapped ramp
		// so team colours follow the player, everything else is the colour as baked.
		vec4 shadec = texture2D(Palette, vec2(index, shadeRow));
		float mapped = shadec.a * 255.0;
		if (mapped < 0.5)
			discard;

		vec4 color = mapped > 15.5 && mapped < 31.5
			? texture2D(Palette, vec2(shadec.a, PaletteRows.x))
			: vec4(shadec.rgb, 1.0);
		if (color.a < 0.01)
			discard;

		gl_FragColor = color;
	}
	else
	{
		// Original RA2 shadow: that pass draws the same model with the flat shadow palette, which
		// halves whatever ground it covers and keeps its colour. At screen resolutions the
		// original's four interleaved stipples close up into a solid shadow with the same 2px
		// edge as the unit, which is what this pass produces. DiffuseLight is zero for the shadow
		// pass only, so the lit path above is never affected.
		vec4 color = texture2D(Palette, vec2(index, PaletteRows.x));
		if (color.a < 0.01)
			discard;

		vec4 y = texture2D(DiffuseTexture, vTexCoord.pq);
		vec4 normal = (2.0 * texture2D(Palette, vec2(dot(y, vNormalsMask), PaletteRows.y)) - 1.0);
		vec3 intensity = AmbientLight + DiffuseLight * max(dot(normal, LightDirection), 0.0);
		gl_FragColor = vec4(intensity * color.rgb, color.a);
	}
	#else
	vec4 x = texture(DiffuseTexture, vTexCoord.st);
	float index = dot(x, vChannelMask);

	if (VplRows.y > 0.0 && dot(DiffuseLight, vec3(1.0)) > 0.0)
	{
		vec4 y = texture(DiffuseTexture, vTexCoord.pq);
		vec4 normal = (2.0 * texture(Palette, vec2(dot(y, vNormalsMask), PaletteRows.y)) - 1.0);
		// Low shade rows darken the palette entry and high rows brighten it (checked against
		// unittem.pal: index 40 maps to 47 at row 2 and to 33 at row 14), so a face pointing
		// into the light takes the high rows - the sign is added, not subtracted.
		float shade = clamp(floor(8.5 + 6.0 * dot(normal, LightDirection)), 0.0, 31.0);
		float shadeRow = VplRows.x + (shade + 0.5) * VplRows.y;
		vec4 shadec = texture(Palette, vec2(index, shadeRow));
		float mapped = shadec.a * 255.0;
		if (mapped < 0.5)
			discard;

		vec4 color = mapped > 15.5 && mapped < 31.5
			? texture(Palette, vec2(shadec.a, PaletteRows.x))
			: vec4(shadec.rgb, 1.0);
		if (color.a < 0.01)
			discard;

		fragColor = color;
	}
	else
	{
		vec4 color = texture(Palette, vec2(index, PaletteRows.x));
		if (color.a < 0.01)
			discard;

		vec4 y = texture(DiffuseTexture, vTexCoord.pq);
		vec4 normal = (2.0 * texture(Palette, vec2(dot(y, vNormalsMask), PaletteRows.y)) - 1.0);
		vec3 intensity = AmbientLight + DiffuseLight * max(dot(normal, LightDirection), 0.0);
		fragColor = vec4(intensity * color.rgb, color.a);
	}
	#endif
}
