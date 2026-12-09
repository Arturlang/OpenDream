// TG-2 (/tg/ preferences: the character preview is black). tg keeps an atom's filters in filter_data (lists) and
// filter_cache (the filter objects), and sets atom.filters = filter_cache after each change (code/datums/datum.dm
// add_filter / remove_filter, BINARY_INSERT_DEFINE from code/__HELPERS/_lists.dm). The lighting plate gets
// "emissives" (alpha mask, priority 1) in Initialize, then light_cutdown (3) and light_cutup (4), and both are
// removed and added again on each cutoff change. In the game on OD only light_cutup was left in its filters.
#define COMPARE_KEY __BIN_LIST[__BIN_MID]
#define SORT_PRIORITY_INDEX(list) (list["priority"])
#define SORT_VAR_NO_TYPE(varname) var/varname
#define BINARY_INSERT_DEFINE(INPUT, LIST, TYPECONT, COMPARE, COMPARISON, COMPTYPE) \
	do {\
		var/list/__BIN_LIST = LIST;\
		var/__BIN_CTTL = length(__BIN_LIST);\
		if(!__BIN_CTTL) {\
			__BIN_LIST += INPUT;\
		} else {\
			var/__BIN_LEFT = 1;\
			var/__BIN_RIGHT = __BIN_CTTL;\
			var/__BIN_MID = (__BIN_LEFT + __BIN_RIGHT) >> 1;\
			##TYPECONT(__BIN_ITEM);\
			while(__BIN_LEFT < __BIN_RIGHT) {\
				__BIN_ITEM = COMPTYPE;\
				if(##COMPARISON(__BIN_ITEM) <= ##COMPARISON(COMPARE)) {\
					__BIN_LEFT = __BIN_MID + 1;\
				} else {\
					__BIN_RIGHT = __BIN_MID;\
				};\
				__BIN_MID = (__BIN_LEFT + __BIN_RIGHT) >> 1;\
			};\
			__BIN_ITEM = COMPTYPE;\
			__BIN_MID = ##COMPARISON(__BIN_ITEM) > ##COMPARISON(COMPARE) ? __BIN_MID : __BIN_MID + 1;\
			__BIN_LIST.Insert(__BIN_MID, INPUT);\
		};\
	} while(FALSE)

/datum/var/list/filter_data
/datum/var/list/filter_cache

/datum/proc/add_filter(name, priority, list/params, update = TRUE)
	var/atom/atom_cast = src
	if(!filter_data)
		filter_data = list()
	if(!filter_cache)
		filter_cache = list()
	var/list/copied_parameters = params.Copy()
	copied_parameters["name"] = name
	copied_parameters["priority"] = priority
	for (var/index in 1 to length(filter_data))
		var/list/filter_info = filter_data[index]
		if (filter_info["name"] != name)
			continue
		filter_data -= list(filter_info)
		filter_cache -= filter_cache[index]
		break

	BINARY_INSERT_DEFINE(list(copied_parameters), filter_data, SORT_VAR_NO_TYPE, copied_parameters, SORT_PRIORITY_INDEX, COMPARE_KEY)

	for (var/index in 1 to length(filter_data))
		var/list/filter_info = filter_data[index]
		if (filter_info["name"] != name)
			continue
		var/list/arguments = filter_info.Copy()
		arguments -= "priority"
		filter_cache.Insert(index, filter(arglist(arguments)))
		break

	if (update)
		atom_cast.filters = filter_cache

/datum/proc/remove_filter(name_or_names, update = TRUE)
	if(!filter_data)
		return
	var/atom/atom_cast = src
	var/list/names = islist(name_or_names) ? name_or_names : list(name_or_names)
	var/list/new_data = list()
	var/list/new_cache = list()
	for (var/index in 1 to length(filter_data))
		var/list/filter_info = filter_data[index]
		if (!(filter_info["name"] in names))
			new_data += list(filter_info)
			new_cache += filter_cache[index]
	filter_data = new_data
	filter_cache = new_cache
	if (update)
		atom_cast.filters = filter_cache

/proc/describe(atom/A)
	var/list/out = list()
	for(var/i in 1 to length(A.filters))
		var/dm_filter/F = A.filters[i]
		out += "[F:type]:[F:name]"
	return "[length(A.filters)] [jointext(out, ",")] cache=[length(A.filter_cache)] data=[length(A.filter_data)]"

/proc/set_cutoff(atom/A, ratio)
	A.remove_filter(list("light_cutdown", "light_cutup"))
	A.add_filter("light_cutdown", 3, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, -ratio,-ratio,-ratio,0)))
	A.add_filter("light_cutup", 4, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, ratio,ratio,ratio,0)))

/proc/regress_run()
	var/obj/O = new
	O.add_filter("emissives", 1, list("type" = "alpha", "render_source" = "*X", "flags" = MASK_INVERSE))
	regress_log("after emissives", describe(O))
	set_cutoff(O, 0.1)
	regress_log("after cutoff 0.1", describe(O))
	set_cutoff(O, 0)
	regress_log("after cutoff 0", describe(O))
	O.add_filter("emissives", 1, list("type" = "alpha", "render_source" = "*Y", "flags" = MASK_INVERSE))
	regress_log("emissives again", describe(O))
	var/list/L = list()
	var/f = filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0,0,0,0))
	L.Insert(1, f)
	L.Insert(1, filter(type = "blur", size = 1))
	regress_log("insert filters into list", length(L))
	var/list/M = list()
	M += L[1]
	M += L[2]
	regress_log("add filters to list", length(M))
	L -= L[1]
	regress_log("remove filter from list", length(L))
