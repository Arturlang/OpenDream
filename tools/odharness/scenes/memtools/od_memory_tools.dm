// Memory windows for admins (OpenDream only, the od_memory() procs). This file is the same in every codebase: the
// adapter next to it overrides the procs in the first block and adds the verbs. Nothing here needs tgui.
#ifdef OPENDREAM
var/global/datum/od_memory_tools/od_memory_tools = new

/datum/od_memory_tools
	/// How many rows a table has at most
	var/top = 100
	/// Window heading of each column
	var/list/headings = list(
		"name" = "Name", "value" = "Now", "type" = "Type", "proc" = "Proc", "count" = "Count",
		"kb" = "KB", "lists_kb" = "Lists KB", "change" = "Change", "now" = "Now", "then" = "At Mark",
		"sleeping" = "Sleeping", "spawned" = "Spawned", "self_ms" = "Self ms", "calls" = "Calls", "average_ms" = "Average ms",
		"client" = "Client", "ping" = "Ping", "entities" = "Entities", "queued" = "Queued", "resent" = "Resent",
		"sent_mb" = "Sent MB", "received_mb" = "Received MB", "files" = "Files", "files_mb" = "Files MB",
		"file_hashes" = "File Hashes", "files_left" = "Files Left", "screen" = "Screen", "images" = "Images",
		"holder" = "Held By", "line" = "Line", "lists" = "Lists", "shared" = "Shared", "items" = "Items",
	)
	/// Rows of Memory Stats
	var/list/names = list(
		"working_set_mb" = "Working set, MB", "private_mb" = "Private bytes, MB", "heap_mb" = "Managed heap, MB",
		"heap_committed_mb" = "Managed heap committed, MB", "gc0" = "Gen 0 collections", "gc1" = "Gen 1 collections",
		"gc2" = "Gen 2 collections", "gc_pause_ms" = "GC pauses in total, ms", "gc_last_pause_ms" = "Last GC pause, ms",
		"machine_free_mb" = "Free on the machine, MB", "machine_total_mb" = "Machine memory, MB", "uptime" = "Uptime, seconds",
		"datums" = "Datums", "mobs" = "Mobs", "movables" = "Objs and other movables", "turfs" = "Turfs", "areas" = "Areas",
		"images" = "Images", "filters" = "Filters", "lists" = "Lists", "alists" = "Alists", "other_lists" = "Built-in lists (vars, args)",
		"others" = "Other objects", "objects" = "All objects", "entities" = "Entities", "appearances" = "Appearances",
		"table_strings" = "Strings in the string table", "files" = "Resource files", "files_kb" = "Resource files loaded, KB",
		"made_files" = "Generated icons and files", "made_files_kb" = "Generated icons and files, KB",
		"pixels_kb" = "Decoded icons, KB", "sleeping" = "Sleeping procs", "spawned" = "Pending spawns", "clients" = "Clients",
	)

// The adapter overrides these

/// Whether the client may see this. Asked for every window and every link in one, so never leave it to the verb alone.
/datum/od_memory_tools/proc/allowed(client/user)
	return FALSE

/// The text file everything shown is added to
/datum/od_memory_tools/proc/log_path()
	return "data/logs/od_memory.log"

/// A line for the admin log, for what every admin should know about
/datum/od_memory_tools/proc/note(client/user, text)
	world.log << "[user.key] [text]"

/datum/od_memory_tools/proc/show_window(client/user, id, title, html, width, height)
	user << browse("<html><head><title>[title]</title></head><body>[html]</body></html>", "window=[id];size=[width]x[height]")

/datum/od_memory_tools/proc/tell(client/user, text)
	user << text

// Windows

/datum/od_memory_tools/proc/show_stats(client/user)
	if(!allowed(user))
		return
	var/list/rows = list()
	var/list/groups = list(od_memory(), od_memory_totals())
	for(var/list/group in groups)
		for(var/name in group)
			rows += list(list("name" = names[name] || name, "value" = group[name]))
	var/list/waiting = od_sleeping_procs(top)
	present(user, "od_memory_stats", "Memory Stats", list(link("Refresh", "stats"), link("Save Full Report", "report")), list(
		"" = rows,
		"Sleeping procs" = waiting["rows"],
	))

/datum/od_memory_tools/proc/show_types(client/user, filter, sizes)
	if(!allowed(user))
		return
	if(sizes)
		note(user, "measured memory by type")
	var/list/result = od_memory_types(filter, top, sizes)
	var/list/info = list("[number(result["objects"])] objects of [number(result["types"])] types")
	if(sizes)
		info += "[number(result["list_items"])] list items"
		info += "server stopped for [number(result["ms"])] ms"
	present(user, "od_memory_types", "Memory By Type", list(
		link("Refresh", "types", list("filter" = filter)),
		link("Measure Sizes", "types", list("filter" = filter, "sizes" = 1)),
	), list("[info.Join(", ")]" = result["rows"]), filter_form("Type", "types", filter))

/datum/od_memory_tools/proc/show_list_holders(client/user, filter, since)
	if(!allowed(user))
		return
	note(user, "measured list holders")
	var/list/result = od_memory_list_holders(filter, top, since)
	if(!result)
		tell(user, "That mark doesn't include list holders, use Mark Lists instead.")
		return
	present(user, "od_memory_list_holders", "List Holders", list(
		link("Refresh", "holders", list("filter" = filter, "mark" = since)),
		link("Mark Lists", "mark_lists"),
	) + since_links("holders", filter), list(
		"[list_info(result, since)], server stopped for [number(result["ms"])] ms" = result["rows"],
	), filter_form("Held by", "holders", filter, since))

/datum/od_memory_tools/proc/show_list_makers(client/user, command = "get", filter, since)
	if(!allowed(user))
		return
	if(command != "get")
		note(user, "[command == "start" ? "started" : "stopped"] tracking list makers")
	var/list/result = od_memory_list_makers(command, filter, top, since)
	if(!result)
		tell(user, "That mark was made before tracking started.")
		return
	var/info = "Not started"
	if(result["running"])
		info = "Running for [duration(result["seconds"])], [list_info(result, since)], server stopped for [number(result["ms"])] ms"
	present(user, "od_memory_list_makers", "List Makers", list(
		link("Start", "makers", list("command" = "start")),
		link("Stop", "makers", list("command" = "stop")),
		link("Refresh", "makers", list("filter" = filter, "mark" = since)),
	) + (result["running"] ? since_links("makers", filter) : list()), list("[info]" = result["rows"]), filter_form("Proc", "makers", filter, since))

/datum/od_memory_tools/proc/list_info(list/result, since)
	. = "[number(result["lists"])] lists, [number(result["items"])] items, [number(result["kb"])] KB"
	if(since)
		. += ", since [since], [duration(result["age"])] ago"

/// Links to compare with each mark
/datum/od_memory_tools/proc/since_links(action, filter)
	. = list()
	var/list/marks = od_memory_marks()
	for(var/name in marks)
		. += link("Since [name] ([duration(marks[name])] ago)", action, list("filter" = filter, "mark" = name))

/// With lists it also saves the list holders, which stops the server for a moment
/datum/od_memory_tools/proc/mark(client/user, lists)
	if(!allowed(user))
		return
	var/name = input(user, "Name of the mark. Memory Growth shows what changed since then.", "Mark Memory", time2text(world.timeofday, "hh:mm")) as text|null
	if(!name || !allowed(user))
		return
	name = copytext(name, 1, 41)
	if(lists)
		note(user, "marked list holders")
	od_memory_mark(name, lists)
	tell(user, "Marked memory as \"[html_encode(name)]\".")

/datum/od_memory_tools/proc/show_growth(client/user, name, filter)
	if(!allowed(user))
		return
	var/list/marks = od_memory_marks()
	if(!length(marks))
		tell(user, "There are no marks yet, use Mark Memory first.")
		return
	if(isnull(name) || isnull(marks[name]))
		name = marks[length(marks)]
	var/list/links = list()
	for(var/other in marks)
		links += link("[other] ([duration(marks[other])] ago)", "growth", list("mark" = other))
	var/list/growth = od_memory_growth(name, filter, top)
	var/list/totals = list()
	for(var/list/row in growth["totals"])
		if(row["change"] && row["name"] != "uptime")
			row["name"] = names[row["name"]] || row["name"]
			totals += list(row)
	present(user, "od_memory_growth", "Memory Growth", links, list(
		"Types since [name], [duration(growth["age"])] ago" = growth["rows"],
		"Sleeping procs" = growth["procs"],
		"Totals" = totals,
	))

/datum/od_memory_tools/proc/show_proc_times(client/user, command = "get")
	if(!allowed(user))
		return
	if(command != "get")
		note(user, "[command == "start" ? "started" : "stopped"] timing procs")
	var/list/result = od_proc_times(command, top)
	var/state = "Not started"
	if(result["running"])
		state = "Running for [duration(result["seconds"])]"
	else if(result["seconds"])
		state = "Stopped after [duration(result["seconds"])]"
	present(user, "od_memory_procs", "Proc Times", list(
		link("Start", "procs", list("command" = "start")),
		link("Stop", "procs", list("command" = "stop")),
		link("Refresh", "procs"),
	), list("[state], [number(result["total_ms"])] ms in procs" = result["rows"]))

/datum/od_memory_tools/proc/show_clients(client/user)
	if(!allowed(user))
		return
	var/list/rows = od_client_stats()
	for(var/list/row in rows)
		var/client/player = row["client"]
		row["client"] = player.key
	present(user, "od_memory_clients", "Client Traffic", list(link("Refresh", "clients")), list("" = rows))

/datum/od_memory_tools/Topic(href, list/href_list)
	var/client/user = usr?.client
	if(!user || !allowed(user))
		return
	switch(href_list["od_memory"])
		if("stats")
			show_stats(user)
		if("types")
			show_types(user, href_list["filter"], text2num(href_list["sizes"] || "0"))
		if("growth")
			show_growth(user, href_list["mark"])
		if("holders")
			show_list_holders(user, href_list["filter"], href_list["mark"])
		if("makers")
			var/command = href_list["command"]
			show_list_makers(user, (command == "start" || command == "stop") ? command : "get", href_list["filter"], href_list["mark"])
		if("mark_lists")
			mark(user, TRUE)
		if("procs")
			var/command = href_list["command"]
			show_proc_times(user, (command == "start" || command == "stop") ? command : "get")
		if("clients")
			show_clients(user)
		if("report")
			var/ms = od_memory_report(log_path())
			tell(user, isnull(ms) ? "Could not write [log_path()]." : "Saved to [log_path()].")

// Tables

/datum/od_memory_tools/proc/link(text, action, list/params)
	var/href = "byond://?src=\ref[src];od_memory=[action]"
	for(var/key in params)
		if(params[key])
			href += ";[key]=[url_encode("[params[key]]")]"
	return "<a href='[href]'>[html_encode(text)]</a>"

/datum/od_memory_tools/proc/filter_form(label, action, filter, since)
	. = "<form action='byond://' method='get'><input type='hidden' name='src' value='\ref[src]'><input type='hidden' name='od_memory' value='[action]'>"
	if(since)
		. += "<input type='hidden' name='mark' value='[html_encode(since)]'>"
	. += "[label]: <input type='text' name='filter' value='[html_encode(filter)]'> <input type='submit' value='Filter'></form>"

/datum/od_memory_tools/proc/number(value)
	if(abs(value) < 1)
		return "[round(value, 0.001)]"
	if(abs(value) < 1000)
		return "[round(value, 0.01)]"
	return num2text(round(value), 12)

/datum/od_memory_tools/proc/duration(seconds)
	if(seconds < 60)
		return "[round(seconds)] s"
	if(seconds < 3600)
		return "[round(seconds / 60)] min"
	return "[round(seconds / 3600)] h [round(seconds / 60) % 60] min"

/// Shows tables (heading = rows) and adds them to the log
/datum/od_memory_tools/proc/present(client/user, id, title, list/links, list/tables, form = "")
	var/list/html = list({"<style>
		.od_memory table { border-collapse: collapse; margin-bottom: 1em; }
		.od_memory th { cursor: pointer; text-align: left; }
		.od_memory th, .od_memory td { padding: 1px 8px; border-bottom: 1px solid #888; }
		.od_memory td.n { text-align: right; }
		</style><script>
		function od_sort(cell) {
			var table = cell.parentNode.parentNode.parentNode, body = table.tBodies\[0], column = cell.cellIndex;
			var rows = Array.prototype.slice.call(body.rows), down = cell.getAttribute('data-down') != '1';
			var value = function(row) { var text = row.cells\[column].textContent, n = parseFloat(text); return isNaN(n) ? text : n; };
			rows.sort(function(a, b) { var x = value(a), y = value(b); return (x < y ? -1 : x > y ? 1 : 0) * (down ? -1 : 1); });
			for(var i = 0; i < rows.length; i++) body.appendChild(rows\[i]);
			cell.setAttribute('data-down', down ? '1' : '0');
		}
		</script><div class='od_memory'><p>[links.Join(" | ")]</p>[form]"})
	var/list/log = list("==== [time2text(world.timeofday, "YYYY-MM-DD hh:mm:ss")] [title]")
	for(var/heading in tables)
		var/list/rows = tables[heading]
		if(heading)
			html += "<b>[html_encode(heading)]</b>"
			log += "== [heading]"
		if(!length(rows))
			html += "<p>None</p>"
			log += "None"
			continue
		var/list/columns = rows[1]
		var/list/titles = list()
		for(var/column in columns)
			titles += headings[column] || column
		html += "<table><thead><tr><th onclick='od_sort(this)'>[titles.Join("</th><th onclick='od_sort(this)'>")]</th></tr></thead><tbody>"
		log += titles.Join("\t")
		for(var/list/row in rows)
			var/cells = ""
			var/list/plain = list()
			for(var/column in row)
				var/value = row[column]
				if(isnum(value))
					value = number(value)
					cells += "<td class='n'>[value]</td>"
				else
					value = isnull(value) ? "-" : "[value]"
					cells += "<td>[html_encode(value)]</td>"
				plain += value
			html += "<tr>[cells]</tr>"
			log += plain.Join("\t")
		html += "</tbody></table>"
	html += "</div>"
	text2file(log.Join("\n"), log_path())
	show_window(user, id, title, html.Join(), 900, 600)
#endif
