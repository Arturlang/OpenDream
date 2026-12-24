// OpenDream only. What the server's memory goes to, for admin tools and logs. Nothing here checks who asks: that's up
// to the game. Sizes are in KB or MB as the name says. Results with rows have them as list(list(column = value, ...), ...),
// biggest first, at most Top of them (0: all). "ms" is how long the call held up the server.

// The process and the machine now, as list(name = number). Cheap, and doesn't run a garbage collection.
// working_set_mb, private_mb: the whole process. heap_mb: objects of the garbage collected heap, dead ones not
// collected yet included. heap_committed_mb: what that heap has from the system. gc0, gc1, gc2: collections by
// generation. gc_pause_ms, gc_last_pause_ms: how long they stopped the server, in all and the last one.
// machine_free_mb, machine_total_mb, uptime (seconds).
proc/od_memory()

// Counts of what exists now, as list(name = number): datums, mobs, movables, turfs, areas, images, filters, lists,
// alists, other_lists (vars, args, contents), others, objects (all of those), entities, appearances, table_strings
// (texts of the code and of ref(), not those made while running), files, files_kb, made_files (icons made while
// running and other files with no file on disk), made_files_kb, pixels_kb (decoded icons), sleeping, spawned, clients.
proc/od_memory_totals()

// How many objects of each exact type exist: list(ms, objects, types, rows = list(list(type, count), ...)). The counts
// are kept up to date all the time, so this is cheap. Prefix: a path (the type and its subtypes) or any text in the path.
// With Sizes it reads every object (the server stops for "ms") and sorts by size. Rows also get kb: the objects, their
// var tables and for /list and /alist the items; and lists_kb: plain lists that only a var of the object holds, which
// are in the row of /list too. The result also gets list_items. Not counted: texts, appearances, the entity of a
// movable, lists held by more than one thing or inside other lists.
proc/od_memory_types(Prefix, Top = 50, Sizes = 0)

// To find leaks: keeps the counts of now under a name. Cheap, and any number of marks (the oldest goes after 100).
// The same name again replaces the mark. Gives "ms".
proc/od_memory_mark(Name = "mark")
proc/od_memory_unmark(Name)
// list(name = seconds since it was made)
proc/od_memory_marks()
// What changed since a mark, biggest growth first; null if there's no such mark. list(ms, age (seconds),
// rows = list(list(type, change, now, then), ...), procs = the same by waiting proc, totals = the same for od_memory()
// and od_memory_totals()). Types with no change are left out.
proc/od_memory_growth(Name = "mark", Prefix, Top = 50)

// Procs waiting in sleep() or for an answer, and spawn()s not begun yet: list(ms, sleeping, spawned,
// rows = list(list(proc, sleeping, spawned), ...))
proc/od_sleeping_procs(Top = 50)

// Time spent in each DM proc, with the built-in procs it calls and without the DM procs it calls. Cmd: "start" (clears),
// "stop", "get". Each gives list(ms, running, seconds, total_ms, rows = list(list(proc, self_ms, calls, average_ms), ...)).
// calls: also counts each time it goes on after a sleep. While it runs, each proc call costs a little more.
proc/od_proc_times(Cmd = "get", Top = 50)

// list(list(client, ping, entities (in its view and always sent), queued (messages waiting for room on the link),
// resent (messages), sent_mb, received_mb, files, files_mb, file_hashes (sent instead of a file it may have), files_left
// (of the preload), screen, images), ...). Null where the engine doesn't know.
proc/od_client_stats()

// Adds all of the above and the growth since each mark to a text file, tab separated. File is a path as in text2file().
// With Sizes also what lists there are: by kind, those with the same content, and the vars that hold the most.
// Gives "ms", or null if the file can't be written.
proc/od_memory_report(File, Sizes = 0, Top = 0)
