// Values from BYOND 516.1686 (passes there)
/proc/RunTest()
	var/obj/O = new()
	var/matrix/M = matrix(1, 2, 3, 4, 5, 6)
	var/sound/S = sound("sound.ogg", 1, 1, 2, 75)

	ASSERT(isnull(S.file)) // BYOND 516: null when the file does not exist
	ASSERT(S.repeat == 1)
	ASSERT(S.wait == 1)
	ASSERT(S.channel == 2)
	ASSERT(S.volume == 75)

	S.atom = O
	S.transform = M
	S.pitch = 1.5
	S.pan = -20
	S.params = list("flag" = "value")
	S.falloff = 2
	S.x = 3
	S.y = 4
	S.z = 5
	S.environment = 6
	S.echo = 7
	S.len = 8
	S.priority = 9
	S.status = SOUND_PAUSED

	ASSERT(S.atom == O)
	ASSERT(S.transform == M)
	ASSERT(S.pitch == 1.5)
	ASSERT(S.pan == -20)
	ASSERT(S.params["flag"] == "value")
	ASSERT(S.falloff == 2)
	ASSERT(S.x == 3)
	ASSERT(S.y == 4)
	ASSERT(S.z == 5)
	ASSERT(S.environment == 6)
	ASSERT(S.echo == 7)
	ASSERT(S.len == 8)
	ASSERT(S.priority == 9)
	ASSERT(S.status == SOUND_PAUSED)

	// sound(S) is a new sound of S.file (null here) with the default values
	var/sound/copy = sound(S)
	ASSERT(copy != S)
	ASSERT(isnull(copy.file))
	ASSERT(isnull(copy.repeat))
	ASSERT(copy.volume == 100)

	O.icon_w = 16
	O.icon_z = 2
	ASSERT(O.icon_w == 16)
	ASSERT(O.icon_z == 2)

	del(O)
