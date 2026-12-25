# Adding your game's options to the OpenDream menu

The client has an OpenDream menu with its own options (VSync, volume and so on). Your game can add options to it, and
they show up in a submenu of their own. It's called Game unless you name it. If your game adds none, players don't see
that submenu.

An option is a normal skin menu element inside `opendream_game`. You can add it with `winset()` or write it in the skin.

## With winset

Add the options when a client joins:

```dm
#ifdef OPENDREAM
/client/New()
	. = ..()
	winset(src, "my_fog", list("parent" = "opendream_game", "name" = "Thick fog", "can-check" = "true", "command" = "set-fog \[\[my_fog.is-checked]]"))

/client/verb/set_fog(on as num)
	set hidden = TRUE
	set name = "set-fog"
	src << "Fog is [on ? "on" : "off"]."
#endif
```

A client that stays connected when the world reboots keeps its menu. Adding the same id again is fine.

## In the skin

```
menu "game_options"
	elem "my_fog"
		name = "Thick fog"
		category = "opendream_game"
		can-check = true
		command = "set-fog [[my_fog.is-checked]]"
```

You can put these in any menu in the skin, and OpenDream moves them to the right place. A menu that no window uses
works well, because then BYOND players don't see it.

## The submenu's name

Set the name of `opendream_game`, either when a client joins:

```dm
winset(src, "opendream_game", "name=\"My Station\"")
```

or in the skin, next to your options:

```
	elem "opendream_game"
		name = "My Station"
```

## Groups

With a lot of options, sort them into submenus. Leave out the command and use the submenu's id as the `parent`:

```dm
winset(src, "my_visuals", list("parent" = "opendream_game", "name" = "Visuals"))
winset(src, "my_fog", list("parent" = "my_visuals", "name" = "Thick fog", "can-check" = "true", "command" = "set-fog \[\[my_fog.is-checked]]"))
```

A submenu is hidden while everything in it is hidden.

## A choice

Make a submenu and give its entries the same `group`. Only one of them is checked at a time.

```dm
winset(src, "my_hud", list("parent" = "opendream_game", "name" = "HUD size"))
winset(src, "my_hud_small", list("parent" = "my_hud", "name" = "Small", "can-check" = "true", "group" = "my_hud", "command" = "set-hud 1"))
winset(src, "my_hud_large", list("parent" = "my_hud", "name" = "Large", "can-check" = "true", "group" = "my_hud", "command" = "set-hud 2"))
```

## Saving

The client doesn't save options that run your verbs. Save them with your other preferences, and set `is-checked=true`
on the right entry when the player joins.

## Client settings

Some features are built into the client but need your game to do something first. Use `.opendream` and the setting's
name as the command:

```dm
winset(src, "my_zerog", list("parent" = "opendream_game", "name" = "Zero-g pixel movement", "can-check" = "true", "command" = ".opendream zerog_walk"))
```

The client saves the player's pick and keeps the check mark right. While your game doesn't provide what the setting
needs, the option is hidden.

| Setting | What it does | What it needs |
|---|---|---|
| `engine_lighting` | Draws the engine's light instead of the game's | `od_light_plane()` |
| `light_look` | Lights cast soft shadows | `od_light_plane()` |
| `light_anim` | Lights flicker and pulse | `od_light_plane()`, `od_light_anim()` |
| `light_shadow_fill_on` | Fills in shadows that other lights reach | `od_light_plane()` |
| `light_wall_fade` | Walls get darker towards their far side | `od_light_plane()` |
| `light_feather_on` | Softens the edges of shadows and of the line of sight | `od_light_plane()` or line of sight |
| `sight_picture` | Draws the line of sight like SS14 | `od_sight_picture_choice(1)` |
| `zerog_walk` | Read it with `od_zerog_walk(client)` | `od_zerog_walk_choice(1)` |
| `grav_walk` | Read it with `od_grav_walk(client)` | `od_grav_walk_choice(1)` |
| `shuttle_camera` | 0 keeps the ship upright, 1 keeps north up | Ships made with `/datum/od_grid` |

For a setting with several values, put the value after the name and add an entry for each one:

```dm
winset(src, "my_cam", list("parent" = "opendream_game", "name" = "Shuttle camera"))
winset(src, "my_cam_ship", list("parent" = "my_cam", "name" = "Ship up", "can-check" = "true", "command" = ".opendream shuttle_camera 0"))
winset(src, "my_cam_world", list("parent" = "my_cam", "name" = "World up", "can-check" = "true", "command" = ".opendream shuttle_camera 1"))
```

## Changing an option later

These work on any option you added:

```dm
winset(src, "my_cam_world", "is-checked=true") // for this session, the player's saved pick stays
winset(src, "my_cam_world", "is-disabled=true")
winset(src, "my_fog", "parent=none") // removes it
```
