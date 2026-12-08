// Values from BYOND 516.1686 (passes there). A center on no map: range() and view() give its visible
// contents, then the center; orange() and oview() give nothing. view() hides invisibility 101 as range() does.
/obj/box
/obj/item
/obj/hidden
	invisibility = 101
/mob/m

/proc/types_of(list/L)
	var/list/out = list()
	for(var/atom/A in L)
		out += A.type
	return out.Join(";")

/proc/RunTest()
	var/obj/box/box = new
	new /obj/item(box)
	new /obj/hidden(box)
	ASSERT(types_of(range(1, box)) == "/obj/item;/obj/box")
	ASSERT(types_of(range(0, box)) == "/obj/item;/obj/box")
	ASSERT(types_of(view(1, box)) == "/obj/item;/obj/box")
	ASSERT(length(orange(1, box)) == 0)
	ASSERT(length(oview(1, box)) == 0)

	var/mob/m/M = new
	ASSERT(types_of(range(1, M)) == "/mob/m")
