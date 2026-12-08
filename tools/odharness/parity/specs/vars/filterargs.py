"""filter() with a named argument the filter type does not have (/tg/ healthdoll: an outline filter made with
alpha = 0, then animate(filter, alpha = 200)). Is the argument an error, ignored, or kept and readable?
fa_*() read vars with the ':' operator in try/catch, so a missing var prints as ERR <message>.
"""
from gen import dm_str

HELPERS = r'''
/proc/fa_alpha(F)
	try
		return "alpha=[F:alpha]"
	catch(var/exception/e)
		return "alpha=ERR [e.name]"

/proc/fa_bogus(F)
	try
		return "bogus=[F:bogus]"
	catch(var/exception/e)
		return "bogus=ERR [e.name]"

/proc/fa_size(F)
	try
		return "size=[F:size]"
	catch(var/exception/e)
		return "size=ERR [e.name]"

/proc/fa_set(F)
	try
		F:alpha = 7
	catch(var/exception/e)
		return "set ERR [e.name]"
	return fa_alpha(F)

/proc/fa_outline(F)
	var/list/out = list()
	try
		out += "type=[F:type]"
	catch(var/exception/e1)
		out += "type=ERR"
	try
		out += "color=[F:color]"
	catch(var/exception/e2)
		out += "color=ERR"
	out += fa_size(F)
	out += fa_alpha(F)
	try
		out += "flags=[F:flags]"
	catch(var/exception/e3)
		out += "flags=ERR"
	return jointext(out, " ")
'''

TYPES = ["alpha", "angular_blur", "bloom", "blur", "color", "displace", "drop_shadow", "layer", "motion_blur",
         "outline", "radial_blur", "rays", "ripple", "wave"]


def build(s):
    s.dm(HELPERS)
    q = dm_str
    for t in TYPES:
        # Made at all, with an unknown argument
        s.body("filterargs.make", [f'var/F = filter(type = {q(t)}, alpha = 0)'], '"[F]"')
        s.body("filterargs.make", [f'var/F = filter(type = {q(t)}, bogus = 1)'], '"[F]"')
        # Read back through vars and ':'
        s.body("filterargs.read", [f'var/F = filter(type = {q(t)}, alpha = 0)'], 'fa_alpha(F)')
        s.body("filterargs.read", [f'var/F = filter(type = {q(t)}, alpha = 0)'], 'fa_alpha(F)')
        s.body("filterargs.read", [f'var/F = filter(type = {q(t)}, bogus = 1)'], 'fa_bogus(F)')
        s.body("filterargs.read", [f'var/F = filter(type = {q(t)})'], 'fa_alpha(F)')
        # Set after it is made
        s.body("filterargs.set", [f'var/F = filter(type = {q(t)})'], 'fa_set(F)')
    # Is alpha the alpha of the color?
    for t, extra in [("outline", ""), ("drop_shadow", ""), ("rays", ""), ("outline", ', color = "#ff000080"'),
                     ("drop_shadow", ', color = "#ff000080"'), ("rays", ', color = "#ff000080"')]:
        s.body("filterargs.color", [f'var/F = filter(type = {q(t)}{extra})'], '"[F:color] [F:alpha]"')
        s.body("filterargs.color", [f'var/F = filter(type = {q(t)}{extra}, alpha = 0)'], '"[F:color] [F:alpha]"')
        s.body("filterargs.color", [f'var/F = filter(type = {q(t)}{extra})', 'F:alpha = 64'], '"[F:color] [F:alpha]"')
        s.body("filterargs.color", [f'var/F = filter(type = {q(t)}{extra})', 'F:color = "#00ff0040"'], '"[F:color] [F:alpha]"')
    for t in ["color", "layer"]:
        s.body("filterargs.color", [f'var/F = filter(type = {q(t)}, alpha = 0.5)'], '"[F:alpha]"')
        s.body("filterargs.color", [f'var/F = filter(type = {q(t)}, alpha = 300)'], '"[F:alpha]"')
    s.body("filterargs.color", ['var/F = filter(type = "rays", alpha = 300)'], '"[F:color] [F:alpha]"')
    s.body("filterargs.color", ['var/F = filter(type = "outline", alpha = 300)'], '"[F:color] [F:alpha]"')
    s.body("filterargs.color", ['var/F = filter(type = "outline", alpha = 0.5)'], '"[F:color] [F:alpha]"')
    # The /tg/ healthdoll case, on an atom's filters list
    hd = ['var/obj/O = parity_track(new /obj(locate(1, 1, 1)))',
          'O.filters += filter(type = "outline", color = "#FF0033", alpha = 0, size = 1.2)']
    s.body("filterargs.atom", hd, 'length(O.filters)')
    s.body("filterargs.atom", hd, 'fa_outline(O.filters[1])')
    s.body("filterargs.atom", hd, 'fa_alpha(O.filters[1])')
    s.body("filterargs.atom", hd + ['animate(O.filters[1], alpha = 200, time = 10, loop = -1)'], 'fa_alpha(O.filters[1])')
    s.body("filterargs.atom", hd + ['animate(O.filters[1], size = 3, time = 10)'], 'fa_size(O.filters[1])')
    # animate() of a filter: the vars read back after the call
    ob = ['var/obj/O = parity_track(new /obj(locate(1, 1, 1)))']
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "outline", size = 1, alpha = 0)',
                                    'animate(O.filters[1], alpha = 200, time = 10, loop = -1)', 'animate(alpha = 50, time = 10)'],
           'fa_outline(O.filters[1])')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "drop_shadow", x = 1)',
                                    'animate(O.filters[1], x = 5, y = 2, time = 10, flags = ANIMATION_RELATIVE)'],
           '"[O.filters[1]:x] [O.filters[1]:y]"')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "outline", color = "#ff0000")',
                                    'animate(O.filters[1], color = "#00ff0080", time = 5)'], 'fa_outline(O.filters[1])')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "blur", size = 1)', 'animate(O.filters[1], bogus = 3, time = 5)'],
           'fa_size(O.filters[1])')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "blur", size = 1)', 'animate(O.filters[1], size = 4, time = 5)',
                                    'animate(O.filters[1])'], 'fa_size(O.filters[1])')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "blur", size = 1, name = "b")',
                                    'animate(O.filters["b"], size = 4, time = 5)'], 'fa_size(O.filters["b"])')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "wave", x = 1, size = 2, offset = 0)',
                                    'animate(O.filters[1], offset = 3, size = 5, time = 5, easing = SINE_EASING)'],
           '"[O.filters[1]:offset] [O.filters[1]:size]"')
    s.body("filterargs.anim", ['var/F = filter(type = "blur", size = 1)', 'animate(F, size = 4, time = 10)'], 'fa_size(F)')
    s.body("filterargs.anim", ob + ['O.filters += filter(type = "blur", size = 1)', 'animate(O.filters[1], size = 4, time = 5)'],
           'length(O.filters)')
    s.body("filterargs.make", ['var/F = filter(type = "blur", name = "nm")'], '"[F]"')
    s.body("filterargs.atom", ['var/obj/O = parity_track(new /obj(locate(1, 1, 1)))',
                               'O.filters += filter(type = "outline", size = 1, alpha = 0)',
                               'O.filters += filter(type = "blur", size = 1)'], 'length(O.filters)')
    s.body("filterargs.atom", ['var/obj/O = parity_track(new /obj(locate(1, 1, 1)))',
                               'O.filters = list(filter(type = "outline", size = 1, alpha = 0), filter(type = "blur", size = 2))'],
           'fa_size(O.filters[2])')
