// image.override reads back what was set, also after appearance = (TGMC's order copies; statpanel reads it)
/proc/RunTest()
	var/image/I = image(null)
	ASSERT(I.override == 0)
	I.override = TRUE
	ASSERT(I.override == 1)
	var/mutable_appearance/M = new
	I.appearance = M
	I.override = 1
	ASSERT(I.override == 1)
	I.override = 0
	ASSERT(I.override == 0)
