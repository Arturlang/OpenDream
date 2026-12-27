// catch(E) with an existing var

var/global_ex
/datum/d
	var/field
/proc/thrower(x)
	throw x
/proc/regress_run()
	var/ex
	try
		thrower("one")
	catch(ex)
		regress_log("local", ex)
	regress_log("after", ex)
	var/exception/E
	try
		thrower(new /exception("two"))
	catch(E)
		regress_log("typed", E.name)
	try { thrower("three"); } catch(ex) { regress_log("braces", ex); }
	try { thrower("three b") } catch(ex) { regress_log("braces no semi", ex) }
	try
		thrower("four")
	catch(global_ex)
		regress_log("global", global_ex)
	try
		thrower("five")
	catch
		regress_log("none", "caught")
	try
		thrower("six")
	catch(var/x)
		regress_log("var", x)
	for(var/i in 1 to 2)
		try
			if(i == 2)
				thrower("seven")
			regress_log("no throw", ex)
		catch(ex)
			regress_log("loop", ex)
	try
		try
			thrower("eight")
		catch(ex)
			throw "nested [ex]"
	catch(ex)
		regress_log("nested", ex)
	fields()

/datum/d/proc/test()
	try
		throw "x"
	catch(field)
		regress_log("field", "[field]")
	try
		throw "y"
	catch(src.field)
		regress_log("src.field", "[field]")

/proc/fields()
	var/datum/d/D = new
	D.test()
	var/list/L = list(1)
	try
		throw "z"
	catch(D.field)
		regress_log("D.field", "[D.field]")
