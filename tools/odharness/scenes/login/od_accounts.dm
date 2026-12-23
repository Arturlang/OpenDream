// Example of keeping accounts for auth.mode 3 in a savefile, see docs/password-login.md.
// For the first account, put a line with the name and the output of "OpenDreamServer --login-hash Bob" into first_file.
// After that, od_accounts.AllowFirstPassword("Name") lets the next login under that name set its password.
#ifdef OPENDREAM
var/global/datum/od_accounts/od_accounts = new

/datum/od_accounts
	var/path = "data/od_accounts.sav"
	var/first_file = "data/od_first_logins.txt"
	var/token_days = 30
	// Set this to FALSE while your database is down
	var/ready = TRUE
	// ckey -> the world.time until which they can set their first password
	var/list/first_password = list()

/datum/od_accounts/New()
	if(!fexists(first_file))
		return
	for(var/line in splittext(file2text(first_file), "\n"))
		var/space = findtext(line, " ")
		var/name = copytext(line, 1, space)
		if(space && !Hash(ckey(name)))
			Store(name, trimtext(copytext(line, space + 1)))

/datum/od_accounts/proc/Hash(ckey)
	var/savefile/S = new(path)
	return S["accounts/[ckey]/hash"]

/datum/od_accounts/proc/Name(ckey)
	var/savefile/S = new(path)
	return S["accounts/[ckey]/name"]

// Changing the password also logs out every session
/datum/od_accounts/proc/Store(name, hash)
	var/savefile/S = new(path)
	S["accounts/[ckey(name)]/name"] << name
	S["accounts/[ckey(name)]/hash"] << hash
	S["accounts/[ckey(name)]/tokens"] << list()

/datum/od_accounts/proc/AllowFirstPassword(name, minutes = 10)
	if(!Hash(ckey(name)))
		first_password[ckey(name)] = world.time + minutes * 600

// Only store the hash, so that nobody can log in with a stolen savefile
/datum/od_accounts/proc/AddToken(ckey, token)
	var/savefile/S = new(path)
	var/list/tokens = S["accounts/[ckey]/tokens"] || list()
	for(var/old in tokens.Copy())
		if(tokens[old] < world.realtime)
			tokens -= old
	tokens[od_token_hash(token)] = world.realtime + token_days * 864000
	S["accounts/[ckey]/tokens"] << tokens

/datum/od_accounts/proc/TokenFits(ckey, token)
	var/savefile/S = new(path)
	var/list/tokens = S["accounts/[ckey]/tokens"]
	return tokens && tokens[od_token_hash(token)] > world.realtime

/datum/od_accounts/proc/CancelTokens(ckey)
	var/savefile/S = new(path)
	S["accounts/[ckey]/tokens"] << list()

/world/od_login_hash(key, address, computer_id)
	return od_accounts.ready ? od_accounts.Hash(ckey(key)) : null

/world/od_login(datum/od_login/login)
	if(!od_accounts.ready)
		return list("message" = "Login is unavailable right now. Please try again later.", "retry" = 1)

	var/ckey = ckey(login.key)
	if(login.token)
		if(!od_accounts.TokenFits(ckey, login.token))
			return null
		return list("key" = od_accounts.Name(ckey), "token" = login.token)

	if(!login.password_ok)
		if(od_accounts.Hash(ckey) || od_accounts.first_password[ckey] < world.time)
			return null
		od_accounts.first_password -= ckey
		od_accounts.Store(login.key, login.new_hash())
	else if(login.hash_is_old)
		od_accounts.Store(od_accounts.Name(ckey), login.new_hash())

	var/token = login.new_token()
	od_accounts.AddToken(ckey, token)
	return list("key" = od_accounts.Name(ckey), "token" = token)
#endif
