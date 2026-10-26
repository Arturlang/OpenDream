/savefile
	parent_type = /datum

	var/byond_build = 0
	var/byond_version = 0
	var/cd
	var/list/dir
	var/eof
	var/name

	proc/New(filename, timeout)
	proc/Flush()
	proc/ExportText(path = cd, file)

	proc/ImportText(path = cd, source)

	proc/Lock(timeout)

	proc/Unlock()
