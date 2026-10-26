/regex
	parent_type = /datum

	var/flags
	var/list/group
	var/index
	var/match
	var/name
	var/next
	var/text

	proc/Find(haystack, start = 1, end = 0)

	proc/Find_char(haystack, start = 1, end = 0)

	proc/Replace(haystack, replacement, start = 1, end = 0)

	proc/Replace_char(haystack, replacement, start = 1, end = 0)

proc/regex(pattern, flags)
