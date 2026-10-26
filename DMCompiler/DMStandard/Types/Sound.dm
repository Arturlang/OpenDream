/sound
	parent_type = /datum

	// Same order as BYOND's vars list
	var/x = 0
	var/y = 0
	var/z = 0
	var/len = 0
	var/file = null
	var/params = null
	var/status = 0
	var/channel = null
	var/wait = null
	var/repeat = null
	var/frequency = 0
	var/pan = 0
	var/volume = 100
	var/priority = 0
	var/falloff = 1
	var/environment = -1
	var/echo = null
	var/transform = null
	var/offset = null
	var/pitch = null
	var/atom/atom = null

	// BYOND keeps the args as given. Only file changes: a sound gives its file, text gives the file at that path
	// (or null if there is no file), and a value that is not a file or list gives null.
	New(file, repeat, wait, channel, volume = 100)
		if(istype(file, /sound))
			var/sound/copy_from = file
			file = copy_from.file
		if(istext(file))
			file = (file != "" && fexists(file)) ? file(file) : null
		else if(!isfile(file) && !islist(file))
			file = null

		src.file = file
		src.repeat = repeat
		src.wait = wait
		src.channel = channel
		src.volume = volume
