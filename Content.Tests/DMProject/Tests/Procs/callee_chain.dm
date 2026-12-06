// A walk up the callers with /callee vars in a text (BYOND 516.1686; Ratwood bulk.dm)
/proc/chain()
	var/list/out = list()
	for(var/callee/frame = caller, frame && length(out) < 4, frame = frame.caller)
		out += "[frame.proc.type][frame.file ? " ([frame.file]:[frame.line])" : ""]"
	return out

// callee.proc lets type, name, desc, category and invisibility be read (BYOND 516.1686)
/datum/thing/proc/g()
	var/callee/c = callee
	return list(c.proc.type, "[c.proc]", c.proc.name, c.proc.desc, c.proc.category, c.proc.invisibility)

/datum/thing/verb/v()
	set name = "Vee"
	set desc = "dd"
	set category = "Cat"
	set invisibility = 3
	var/callee/c = callee
	return list(c.proc.type, c.proc.name, c.proc.desc, c.proc.category, c.proc.invisibility)

/proc/RunTest()
	var/list/L = chain()
	ASSERT(length(L) >= 1)
	ASSERT(findtext(L[1], "RunTest"))

	var/datum/thing/t = new
	var/list/G = t.g()
	ASSERT(G[1] == "/datum/thing/proc/g")
	ASSERT(istext(G[1]))
	ASSERT(G[2] == G[1])
	ASSERT(G[3] == "g")
	ASSERT(isnull(G[4]))
	ASSERT(isnull(G[5]))
	ASSERT(G[6] == 0)

	var/list/V = t.v()
	ASSERT(V[1] == "/datum/thing/verb/v")
	ASSERT(V[2] == "Vee")
	ASSERT(V[3] == "dd")
	ASSERT(V[4] == "Cat")
	ASSERT(V[5] == 3)
