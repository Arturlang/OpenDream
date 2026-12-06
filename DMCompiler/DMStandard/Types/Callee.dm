/callee
	var/opendream_procpath/proc
	var/args
	var/callee/caller as /callee|null
	
	var/name as text|null
	var/desc as text|null
	var/category as text|null
	
	var/file as text|null
	var/line as num|null
	
	var/src
	var/usr

// The static type of callee.proc. BYOND has no name for it, but lets these vars be read from it.
// A proc value is not an object of this type.
/opendream_procpath
	var/tmp/type as opendream_compiletimereadonly
	var/name as text|null
	var/desc as text|null
	var/category as text|null
	var/invisibility = 0 as num