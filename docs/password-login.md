# Login with a user name and a password

A server can ask each player for a user name and a password, and the game's DM code decides who gets in and with which
key. The whole connection is encrypted then. It is off by default.

## Turn it on

In the server's `server_config.toml`:

```toml
[auth]
mode = 3
```

and in the game, one or both of the procs below. With mode 3 and neither proc the server does not start. With another
mode the procs are not called, and the server logs a warning that no one has to log in.

| `mode` | Who a player is |
|---|---|
| 0, 1 | an SS14 account (0: or a guest, with `guest@` or `localhost@` in the key) |
| 2 | whoever they say they are; the connection is not encrypted |
| 3 | who the game says they are, after a password or token check |

## The game's side

```dm
#ifdef OPENDREAM
// The stored password hash of this user, null for no account. May sleep (a database, world.Export()).
/world/od_login_hash(key, address, computer_id)

// May this player in? May sleep.
/world/od_login(datum/od_login/login)
#endif
```

The game never gets the password. The server compares it with the hash from `od_login_hash()` and calls `od_login()` with:

| `login.` | |
|---|---|
| `key` | the user name as typed |
| `address`, `computer_id` | as `IsBanned()` gets them |
| `password_ok` | 1 when the password fits the hash |
| `token` | a token from an earlier login, null with a password. The game checks it. |
| `hash_is_old` | 1: store `new_hash()`, new hashes cost more now |
| `new_hash()` | a hash of the password in this login, to store. Null for a wrong password or a token. Sleeps. |
| `new_token()` | a random token to give to this client |

`od_login()` returns:

- null or 0: refused with "Incorrect username or password." (or "Your session has expired. Please log in again.")
- `list("message" = "...")`: refused with this text
- `list("message" = "...", "retry" = 1)`: refused because the game can't check logins right now, e.g. the database is down.
  The client shows the text and keeps its saved token, so the player can just try again later. It doesn't count towards the
  attempt limit. If the lookup in `od_login_hash()` fails, return null there and this from `od_login()`.
- a text: in, with this text as the key. So a login name can stand for another key.
- `list("key" = ..., "token" = ...)`: the same, and the client logs in with the token next time
- 1: in, with the typed name as the key

A runtime error refuses the player. A wrong password never gets in, whatever `od_login()` returns; the one exception is
a user with no account whose first password the game took with `new_hash()`. Then `IsBanned()` and `client/New()` run
with the final key. Not even a player on the server's own PC gets another key (no `localhost@`).

A complete example with accounts in a savefile: `tools/odharness/scenes/login/od_accounts.dm`. It stores the hash of
each token (`od_token_hash()`), lets tokens expire, and can cancel them (`CancelTokens()`). A cancelled or expired token
only makes the client ask for the password again.

## The first account

There is no register window. On the server's PC:

```
OpenDreamServer --login-hash Bob
```

It asks for the password (not shown, not saved) and prints the hash to store for Bob. Use `--data-dir` as for the
server, or `--login-key FILE` with `opendream.login_key_file`: the hash fits this server's key only. In the example the
line `Bob $argon2id$...` goes into `data/od_first_logins.txt`. For more accounts, a trusted player can let the game take
the first password of a name (`AllowFirstPassword()`): whoever logs in with that name first within 10 minutes owns it.

## Keep `od_login_key.txt`

The server makes this file in its data folder at the first start. **Back it up with the accounts.** Every stored hash
depends on it: with a new key no password fits, and every client warns that the server is another one. Several servers
that share accounts need the same file. Who has it can pose as the server and read recorded connections.

## Settings (server)

| | default | |
|---|---|---|
| `opendream.login_attempts` | 6 | failed logins of one address in the window; more are refused without a check. 0: no limit |
| `opendream.login_window` | 300 | that window in seconds |
| `opendream.login_timeout` | 30 | seconds the game has to answer |
| `opendream.login_key_file` | | full path of the key file |

## The player's side

The main menu shows a password box when a server asks for it, and the fingerprint of the server's key. The client keeps
the key and the token of each server in `od_logins.txt` in its data folder; the token is plain text there, as is usual
for such files. With "Remember me: off", the token is only in memory (enough for a reconnect and for
a round restart). The password is never stored. For a start by script: `--cvar opendream.login_file=NAME`, a file in the
client's data folder with the user name and the password on two lines. "Log out" in the menu forgets the saved login of
the address, to log in as someone else. The menu still fills in the user name of the last login.

A client from the SS14 launcher cannot join such a server; it shows why.

## What it protects

- **Reading the traffic**: chat, the map and the login are encrypted (XChaCha20-Poly1305). Only the first, refused
  connection of a join shows the player name in the client's settings. Traffic recorded today can be read later by
  someone who gets the server's key file.
- **Changing the traffic**: a changed packet fails its check and ends the connection. Someone in the path can still drop
  or repeat packets, or cut the connection.
- **A false server**: the client warns and sends nothing when the key is not the one it knows, or when a server that
  asked for a login does not ask any more. At the very first login there is nothing to compare: the player can compare
  the fingerprint with the host's.
- **The password itself** never leaves the player's PC. The client sends a value made with Argon2id from the password,
  the user name and the server's key. The host of a server could try to guess weak passwords from it, slowly; it is no
  use at another server. The game's database has an Argon2id hash of that value.

## For later versions

The client's first message ends with a version byte, and the sealed login is a list of fields where unknown ones are
skipped (`NetLoginFields` in the engine). A new password or a second factor would be another field, and another question
to the player another value of `login` in the refusal, which already carries the reason and the server's key.
