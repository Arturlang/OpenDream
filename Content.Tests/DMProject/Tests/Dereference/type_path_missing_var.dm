// A var read from a type path with ":" is the type's initial value; a var the type does not have is null
// (BYOND 516.1686: null, no runtime). Goonstation: IS_ABSTRACT(type) reads type:_always_abstract of every type.
/datum/tv
/datum/tv/b
	var/final/_always_abstract = TRUE
/datum/tv/c
	var/other = 5

/proc/RunTest()
	var/p = /datum/tv
	ASSERT(isnull(p:_always_abstract))
	p = /datum/tv/b
	ASSERT(p:_always_abstract == 1)
	p = /datum/tv/c
	ASSERT(isnull(p:_always_abstract))
	ASSERT(p:other == 5)
	p = /obj
	ASSERT(isnull(p:_always_abstract))
