// TG-24 (/tg/: sound muting in space not as BYOND). /tg/ keeps many sounds playing that the player does not hear:
// sound tokens and 3D sounds of looping machines out of range (SOUND_MUTE, each on its own numbered channel), and in
// space every sound comes at volume 0 (no air). OD gave each an OpenAL source; past 224 every new sound was dropped
// (a Bubberstation session: 8500 dropped, sounds gone for minutes). BYOND (FMOD) gives voices to the sounds heard.
// Verbs (the test runs them through the probe):
//   fill N KIND: N looping sounds on channels 1..N, KIND mute (SOUND_MUTE) or zero (volume 0, x/z set: space)
//   loud: a sound at volume 100 on channel 900
//   unmute K: SOUND_UPDATE (with the file, as /tg/'s sound_token) volume 50 on channel K; unmutebare K: the same
//   with no file (set_sound_channel_volume)
//   stopall: sound(null) on channel 0
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'ghost.dmi'
	icon_state = "ghost"

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)

/mob/viewer/verb/fill(n as num, kind as text)
	set hidden = TRUE
	for(var/i in 1 to n)
		var/sound/S = sound('tone44k.wav', repeat = 1, channel = i)
		if(kind == "mute")
			S.status = SOUND_MUTE
			S.volume = 50
		else
			S.volume = 0
			S.x = 3
			S.z = 2
			S.falloff = 7
			S.environment = 22
		src << S

/mob/viewer/verb/loud()
	set hidden = TRUE
	src << sound('tone44k.wav', channel = 900, volume = 100)

/mob/viewer/verb/unmute(k as num)
	set hidden = TRUE
	var/sound/S = sound('tone44k.wav', repeat = 1, channel = k, volume = 50)
	S.status = SOUND_UPDATE
	src << S

/mob/viewer/verb/unmutebare(k as num)
	set hidden = TRUE
	var/sound/S = sound(null, channel = k, volume = 50)
	S.status = SOUND_UPDATE
	src << S

/mob/viewer/verb/stopall()
	set hidden = TRUE
	src << sound(null)
