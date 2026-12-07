// TGMC sound (T23): what the client is told to play and what it gives the audio engine. The /sound defaults and
// playsound_local() are TGMC's (code/game/sound.dm): every sound has echo Room -10000 (no reverb for it), x/z are
// tiles from the listener, y is 1, falloff 2 at volume 50, frequency 32000 to 55000 Hz (vary).
// The test reads the client's log with the probe "sounds"; nothing needs to be heard.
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

/sound
	echo = list(0, 0, -10000, -10000, 0, 0, 0, 0.25, 1.5, 1.0, 0, 1.0, 0, 0, 0, 0, 1.0, 0)
	environment = list(100.0, 0.5, -250, -1000, 0, 1.5, 0.75, 1.0, -2000, 0.01, 500, 0.015, 0.25, 0.1, 0.25, 0.1, -10.0, 5000.0, 250.0, 1.0, 10.0, 10.0, 255)

/mob/viewer
	icon = 'ghost.dmi'
	icon_state = "ghost"

/mob/viewer/Login()
	..()
	name = "viewer"
	loc = locate(5, 5, 1)

// The test plays the sounds when the probe is ready: a sound is 2.5 s long and gone 1 s after
/mob/viewer/verb/playsounds()
	set hidden = TRUE
	Sounds()

// TGMC playsound_local() for a source turf dx, dy from the listener
/mob/viewer/proc/PlayAt(dx, dy, vol, freq, channel, is_global = FALSE, file = 'tone44k.wav')
	var/sound/S = sound(file)
	S.wait = 0
	S.channel = channel
	S.volume = vol
	S.frequency = freq
	if(!is_global)
		S.x = dx
		S.z = dy
		S.y = 1
		S.falloff = 1 * max(round(vol * 0.05), 1)
		S.environment = 2
	src << S

/mob/viewer/proc/Sounds()
	// 1: positional, as playsound(): channels 101 to 107
	PlayAt(0, 0, 50, 32000, 101)
	PlayAt(1, 0, 50, 55000, 102)
	PlayAt(-3, 0, 50, 44100, 103)
	PlayAt(5, 0, 50, 44100, 104)
	PlayAt(0, 5, 50, 44100, 105)
	PlayAt(10, 0, 50, 44100, 106)
	PlayAt(3, 4, 50, 44100, 107)
	// a stereo file (a quarter of TGMC's sounds): placed and quieter with distance like a mono one
	PlayAt(10, 0, 50, 22050, 108, FALSE, 'tone_stereo.wav')
	// 2: is_global (no x/z, environment stays the custom list)
	PlayAt(0, 0, 50, 0, 120, TRUE)
	// 3: a plain 3D sound with no echo list: BYOND gives it the room reverb
	var/sound/plain = sound('tone44k.wav', channel = 121, volume = 50)
	plain.echo = null
	plain.x = 2
	plain.environment = 2
	src << plain
	// 4: the same channel again while it plays: the first stops
	src << sound('tone44k.wav', channel = 130, volume = 50)
	sleep(2)
	src << sound('tone44k.wav', channel = 130, volume = 50)
	// 5: SOUND_UPDATE with no file: the volume of the sound on 131 changes, it does not stop
	src << sound('tone44k.wav', channel = 131, volume = 80)
	sleep(2)
	var/sound/update = sound(null, channel = 131, volume = 20)
	update.status = SOUND_UPDATE
	src << update
	// 6: an auto channel (0), then channel 1: the auto one keeps playing
	src << sound('tone44k.wav', channel = 0, volume = 50)
	sleep(1)
	src << sound('tone44k.wav', channel = 1, volume = 50)
	// T77: a bare sound file plays as sound(file), as TGMC's SEND_SOUND(target, 'x.ogg')
	src << 'tone_stereo.wav'
	// 7: frequency as a multiple and as a rate, on a 22050 Hz file
	var/sound/fast = sound('tone22k.wav', channel = 140, volume = 50)
	fast.frequency = 2
	src << fast
	var/sound/rate = sound('tone22k.wav', channel = 141, volume = 50)
	rate.frequency = 44100
	src << rate
	world.log << "soundcheck sent"
