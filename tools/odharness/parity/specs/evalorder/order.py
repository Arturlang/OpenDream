"""Order of evaluation in assignments, index l-values, ++/-- and proc arguments.

Each case logs its side effects in order (eo() appends a name to eo_log and returns its value) and
records the log plus the values after the statement. BYOND evaluates the right side of
L[i] = v before the index of the left side (/tg/ blackbox.dm:283 relies on it).
"""

DEFS = r'''
var/list/eo_log = list()

/proc/eo(name, val)
	global.eo_log += "[name]"
	return val

/proc/eo_res(list/L, extra)
	. = "[jointext(global.eo_log, ",")] | [eo_join(L)] | [extra]"
	global.eo_log = list()

/proc/eo_join(list/L)
	if(!islist(L))
		return "[L]"
	var/list/parts = list()
	for(var/k in 1 to length(L))
		var/x = L[k]
		if(islist(x))
			parts += "([eo_join(x)])"
		else if(istext(x) && !isnull(L[x]))
			parts += "[x]=[islist(L[x]) ? "([eo_join(L[x])])" : L[x]]"
		else
			parts += "[x]"
	return jointext(parts, " ")

/proc/eo_args(a, b, c)
	return "[a],[b],[c]"

/datum/eo_o
	var/list/v
	var/w = 0
	var/datum/eo_o/sub

/datum/eo_o/New()
	v = list(10, 20, 30)

/datum/eo_o/proc/me()
	global.eo_log += "me"
	return src

/proc/eo_rec(list/L, list/key_list, increment, depth = 1)
	if(depth == key_list.len)
		if(L.Find(key_list[depth]))
			L["[key_list[depth]]"] += increment
		else
			var/list/LFI = list(key_list[depth] = increment)
			L += LFI
	else
		if(!L.Find(key_list[depth]))
			var/list/LGD = list(key_list[depth] = list())
			L += LGD
		L["[key_list[depth-1]]"] = .(L["[key_list[depth]]"], key_list, increment, ++depth)
	return L
'''


def build(s):
    s.dm(DEFS)
    R = "eo_res(L, i)"
    pre = ["global.eo_log = list()", "var/i = 1", "var/list/L = list(10, 20, 30, 40)"]

    def c(name, lines, result=R):
        s.body(f"eo_{name}", pre + lines, result)

    # Plain index assignment with side-effect index and value
    c("idx_assign", ['L[eo("i", 2)] = eo("v", 5)'])
    c("idx_append", ['L[eo("i", 2)] += eo("v", 5)'])
    c("idx_sub", ['L[eo("i", 2)] -= eo("v", 5)'])
    c("idx_mul", ['L[eo("i", 2)] *= eo("v", 5)'])
    c("idx_or", ['L[eo("i", 2)] |= eo("v", 5)'])
    c("idx_and", ['L[eo("i", 2)] &= eo("v", 5)'])
    c("idx_into", ['L[eo("i", 2)] := eo("v", 5)'])
    c("idx_listexpr", ['eo("L", L)[eo("i", 2)] = eo("v", 5)'])
    c("idx_listexpr_add", ['eo("L", L)[eo("i", 2)] += eo("v", 5)'])
    c("idx_nested", ['L = list(list(1, 2), list(3, 4))', 'L[eo("i", 2)][eo("j", 1)] = eo("v", 5)'])
    c("idx_nested_add", ['L = list(list(1, 2), list(3, 4))', 'L[eo("i", 2)][eo("j", 1)] += eo("v", 5)'])
    c("idx_output", ['L[eo("i", 2)] << eo("v", 5)'])
    # Through an object's var
    c("field_idx", ['var/datum/eo_o/O = new', 'O.v[eo("i", 2)] = eo("v", 5)'], "eo_res(O.v, i)")
    c("field_idx_add", ['var/datum/eo_o/O = new', 'O.v[eo("i", 2)] += eo("v", 5)'], "eo_res(O.v, i)")
    c("call_field", ['var/datum/eo_o/O = new', 'eo("o", O).w = eo("v", 5)'], "eo_res(O.v, O.w)")
    c("call_field_add", ['var/datum/eo_o/O = new', 'eo("o", O).w += eo("v", 5)'], "eo_res(O.v, O.w)")
    c("call_field_idx", ['var/datum/eo_o/O = new', 'eo("o", O).v[eo("i", 1)] = eo("v", 5)'], "eo_res(O.v, O.w)")
    c("method_field", ['var/datum/eo_o/O = new', 'O.me().w = eo("v", 5)'], "eo_res(O.v, O.w)")
    c("field_chain", ['var/datum/eo_o/O = new', 'O.sub = new /datum/eo_o', 'eo("o", O).sub.w = eo("v", 5)'],
      "eo_res(O.sub.v, O.sub.w)")
    c("field_plain", ['var/datum/eo_o/O = new', 'O.w = eo("v", 5)'], "eo_res(O.v, O.w)")
    # ++ and -- in the index and the value
    c("read_postinc", ['var/x = L[i++]'], "eo_res(L, \"[x] [i]\")")
    c("read_preinc", ['var/x = L[++i]'], "eo_res(L, \"[x] [i]\")")
    c("assign_idx_val_postinc", ['L[i] = i++'])
    c("assign_idx_val_preinc", ['L[i] = ++i'])
    c("assign_idx_postinc_val", ['L[i++] = i'])
    c("assign_idx_preinc_val", ['L[++i] = i'])
    c("assign_both_inc", ['L[++i] = i++'])
    c("assign_both_postinc", ['L[i++] = i++'])
    c("assign_nested_idx", ['var/list/A = list(0, 0, 0, 0)', 'var/list/B = list(1, 2, 3, 4)',
                            'var/list/C = list(10, 20, 30, 40)', 'A[B[i++]] = C[i++]'], "eo_res(A, i)")
    c("add_idx_val_postinc", ['L[i] += i++'])
    c("sub_idx_val_postinc", ['L[i] -= i++'])
    c("mul_idx_val_preinc", ['L[i] *= ++i'])
    c("or_idx_val_postinc", ['L[i] |= i++'])
    c("add_idx_postinc_val", ['L[i++] += i'])
    c("dec_idx", ['L[i] = i--', 'i = 3', 'L[i--] = i'])
    c("local_val_inc", ['var/x = 1', 'x = x++'], "eo_res(L, \"[x]\")")
    c("local_add_inc", ['var/x = 1', 'x += x++'], "eo_res(L, \"[x]\")")
    c("local_add_preinc", ['var/x = 1', 'x += ++x'], "eo_res(L, \"[x]\")")
    c("field_idx_inc", ['var/datum/eo_o/O = new', 'O.v[i] = i++'], "eo_res(O.v, i)")
    c("field_idx_inc2", ['var/datum/eo_o/O = new', 'O.v[i++] = i'], "eo_res(O.v, i)")
    c("assoc_text_idx", ['var/list/K = list("a", "b", "c")', 'var/d = 2', 'L = list("a" = 1, "b" = 2)',
                         'L["[K[d-1]]"] = eo("v", ++d)'], "eo_res(L, d)")
    # Proc arguments
    c("args_inc", ['var/r = eo_args(i++, L[i], i)'], "eo_res(L, r)")
    c("args_eo", ['var/r = eo_args(eo("a", 1), eo("b", 2), eo("c", 3))'], "eo_res(L, r)")
    c("args_named", ['var/r = eo_args(c = eo("c", 3), a = eo("a", 1))'], "eo_res(L, r)")
    c("binary_inc", ['var/r = i++ + L[i]'], "eo_res(L, r)")
    c("binary_eo", ['var/r = eo("a", 1) + eo("b", 2) * eo("c", 3)'], "eo_res(L, r)")
    c("list_ctor_inc", ['var/list/r = list(i++, i++, L[i])'], "eo_res(r, i)")
    # The /tg/ blackbox recursion (blackbox.dm:283)
    c("tg_blackbox", ['L = list()', 'L = eo_rec(L, list("a", "b", "c"), 1)'], "eo_res(L, i)")
    c("tg_blackbox2", ['L = list()', 'L = eo_rec(L, list("a", "b"), 1)', 'L = eo_rec(L, list("a", "b"), 2)'],
      "eo_res(L, i)")
