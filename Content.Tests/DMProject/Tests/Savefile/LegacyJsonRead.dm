// A savefile in the JSON format of older OpenDream versions is read, not refused.
// TGMC preferences in that format stopped client/New before set_macros(), so no key moved the mob.
/datum/legacy_entry
	var/choice = "default"

/proc/RunTest()
	fdel("legacy.sav")
	fdel("legacy.sav.json.bak")
	file("legacy.sav") << @(JSON){"$type":"dir","_nodes":{
"name":{"$type":"primitive","Value":{"Type":1,"Value":"Joe"},"_nodes":{}},
"age":{"$type":"primitive","Value":{"Type":2,"Value":30},"_nodes":{}},
"kind":{"$type":"typepath","TypePath":"/datum/legacy_entry","_nodes":{}},
"plain":{"$type":"list","AssocKeys":[{"$type":"primitive","Value":{"Type":2,"Value":1},"_nodes":{}},{"$type":"primitive","Value":{"Type":2,"Value":2},"_nodes":{}}],"_nodes":{}},
"binds":{"$type":"list","AssocKeys":[{"$type":"primitive","Value":{"Type":1,"Value":"W"},"_nodes":{}},{"$type":"primitive","Value":{"Type":1,"Value":"F3"},"_nodes":{}}],
	"AssocData":[{"$type":"list","AssocKeys":[{"$type":"primitive","Value":{"Type":1,"Value":"North"},"_nodes":{}}],"_nodes":{}},null],"_nodes":{}},
"entries":{"$type":"list","AssocKeys":[{"$type":"objectpath","Path":".0","_nodes":{}}],"_nodes":{
	".0":{"$type":"dir","_nodes":{"type":{"$type":"typepath","TypePath":"/datum/legacy_entry","_nodes":{}},"choice":{"$type":"primitive","Value":{"Type":1,"Value":"first"},"_nodes":{}}}}}},
"sub":{"$type":"dir","_nodes":{"inner":{"$type":"primitive","Value":{"Type":1,"Value":"deep"},"_nodes":{}}}}
}}JSON

	var/savefile/S = new("legacy.sav")
	ASSERT(S["name"] == "Joe")
	ASSERT(S["age"] == 30)
	ASSERT(S["kind"] == /datum/legacy_entry)
	ASSERT(S["sub/inner"] == "deep")

	var/list/plain = S["plain"]
	ASSERT(length(plain) == 2 && plain[2] == 2)

	var/list/binds = S["binds"]
	ASSERT(length(binds) == 2)
	var/list/w = binds["W"]
	ASSERT(islist(w) && w[1] == "North")
	ASSERT(isnull(binds["F3"]))

	var/list/entries = S["entries"]
	var/datum/legacy_entry/E = entries[1]
	ASSERT(istype(E) && E.choice == "first")

	// The old file is kept, and the next write is in the new format
	ASSERT(fexists("legacy.sav.json.bak"))
	S["name"] << "Ann"
	del(S)
	var/savefile/S2 = new("legacy.sav")
	ASSERT(S2["name"] == "Ann")
	ASSERT(S2["age"] == 30)
	del(S2)
	fdel("legacy.sav")
	fdel("legacy.sav.json.bak")
