// world.IsBanned() in /tg/ (tground.py --extra whitelist_probe.dm --keep): after the round player spawned, the
// whitelist is turned on (config USEWHITELIST, as config.txt would) with the player and Allowed1 on it.
// Then a client named NotListed1 must be refused with tg's own text, and Allowed1 must get in. "ODWL ..." lines.
/datum/odround_extra/whitelist/run(client/C)
	CONFIG_SET(flag/usewhitelist, TRUE)
	// ckey() as tg's IsBanned() makes it (OD's ckey keeps the "@" of "localhost@Name")
	GLOB.whitelist = list(C?.ckey, ckey("localhost@Allowed1"))
	world.log << "ODWL on [json_encode(GLOB.whitelist)] key=[C?.key] address=[C?.address] cid=[C?.computer_id]"

/client/New()
	world.log << "ODWL client new key=[key] address=[address] cid=[computer_id]"
	return ..()
