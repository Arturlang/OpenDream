// tg's huskify_image: new /icon(file of 96 states), ColorTone, then image.icon = it. The picture of each state
// must stay as OD made it before the work was done by state (digests from OD main 0c3fdd40).

/icon/proc/husk_tone(tone)
	MapColors(0.3,0.3,0.3, 0.59,0.59,0.59, 0.11,0.11,0.11, 0,0,0)
	var/list/TONE = rgb2num(tone)
	var/gray = round(TONE[1]*0.3 + TONE[2]*0.59 + TONE[3]*0.11, 1)
	var/icon/upper = (255-gray) ? new(src) : null
	if(gray)
		MapColors(255/gray,0,0, 0,255/gray,0, 0,0,255/gray, 0,0,0)
		Blend(tone, ICON_MULTIPLY)
	else SetIntensity(0)
	if(255-gray)
		upper.Blend(rgb(gray,gray,gray), ICON_SUBTRACT)
		upper.MapColors((255-TONE[1])/(255-gray),0,0,0, 0,(255-TONE[2])/(255-gray),0,0, 0,0,(255-TONE[3])/(255-gray),0, 0,0,0,0, 0,0,0,1)
		Blend(upper, ICON_ADD)

/proc/husk_image(image/I)
	var/icon/H = new(I.icon)
	H.husk_tone(rgb(96, 88, 80))
	I.icon = H

/proc/husk_state_digest(icon/I, state)
	var/list/out = list()
	for(var/dir in list(SOUTH, NORTH, EAST, WEST))
		for(var/y in 1 to 32)
			for(var/x in 1 to 32)
				out += "[I.GetPixel(x, y, state, dir)]"
	return md5(jointext(out, ","))

// Timed by DMTests.HuskOfManyStateIconIsFast
/proc/husk_bench()
	for(var/i in 1 to 7)
		var/image/I = image('many_states.dmi', icon_state = "s[i * 10]")
		husk_image(I)

// One husk with a tone not made before: the whole icon is made
var/husk_new_tone = 0
/proc/husk_bench_new()
	var/image/I = image('many_states.dmi', icon_state = "s3")
	var/icon/H = new(I.icon)
	husk_new_tone++
	H.husk_tone(rgb(96, 88, 80 + husk_new_tone))
	I.icon = H

// Resources compare by path in DM, and a made icon has none: compare refs
/proc/husk_same(a, b)
	return "\ref[a]" == "\ref[b]"

/proc/RunTest()
	var/image/I = image('many_states.dmi', icon_state = "s5")
	husk_image(I)
	var/image/J = image('many_states.dmi', icon_state = "s70")
	husk_image(J)
	ASSERT(husk_same(I.icon, J.icon))
	var/husk = husk_state_digest(icon(I.icon), "s5")

	// Other operations or a changed file give another icon
	var/image/K = image('many_states.dmi', icon_state = "s5")
	var/icon/T = new(K.icon)
	T.husk_tone(rgb(90, 88, 80))
	K.icon = T
	ASSERT(!husk_same(K.icon, I.icon) && husk_state_digest(icon(K.icon), "s5") != husk)
	var/icon/S = new('many_states.dmi')
	S.Scale(16, 16)
	S.husk_tone(rgb(96, 88, 80))
	K.icon = S
	ASSERT(!husk_same(K.icon, I.icon))
	var/icon/U = new('many_states.dmi')
	U.husk_tone(rgb(96, 88, 80))
	U.Turn(90)
	K.icon = U
	ASSERT(!husk_same(K.icon, I.icon) && husk_state_digest(icon(K.icon), "s5") != husk)
	var/icon/V = new('many_states.dmi')
	V.husk_tone(rgb(96, 88, 80))
	var/icon/W = new(V)
	K.icon = W
	ASSERT(husk_same(K.icon, I.icon))
	W.Blend(rgb(1, 2, 3), ICON_ADD)
	K.icon = W
	ASSERT(!husk_same(K.icon, I.icon) && husk_state_digest(icon(K.icon), "s5") != husk)
	V.Insert(icon('many_states.dmi', "s1"), "extra")
	K.icon = V
	ASSERT(!husk_same(K.icon, I.icon) && length(icon_states(icon(K.icon))) == 97)

	var/icon/R = icon(I.icon)
	ASSERT(length(icon_states(R)) == 96)
	var/list/got = list(husk_state_digest(R, "s5"), husk_state_digest(R, "s70"), husk_state_digest(R, "s96"))
	world.log << "husk digests: [jointext(got, " ")]"
	ASSERT(jointext(got, " ") == "fb253a2f94d5e00414940f7c5c86e744 451b390122817929988241bfb53b57eb 6df870244ca10f498c99149efd0d1fc2")
