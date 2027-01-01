namespace Workbench;

/// <summary>One check's help: a one- or two-sentence summary, and the longer account of its method in paragraphs.</summary>
internal sealed record ProbeHelpText(string What, string How)
{
    /// <summary>The method's paragraphs: the text split at its blank lines.</summary>
    internal IReadOnlyList<string> Paragraphs => How.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>The help for each check (its tube's right-click, the Findings tab's "?"), by check id, in plain words for a
/// player who installs mods. Each entry is written from the check's own source and its stated limits; a new check gets an
/// entry here. Another check is named by its title (<see cref="ProbeNames.Of"/>), never by a name typed in here.</summary>
internal static class ProbeHelp
{
    /// <summary>What the popup says for a check with no entry.</summary>
    internal const string Missing = "This check has no help text yet.";

    internal static ProbeHelpText? Of(string id) => Table.TryGetValue(id, out var h) ? h : null;

    internal static IReadOnlyDictionary<string, ProbeHelpText> All => Table;

    /// <summary>Another check, as the help names it: its title, quoted.</summary>
    static string Named(string id) => "\"" + ProbeNames.Of(id) + "\"";

    static readonly Dictionary<string, ProbeHelpText> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["loadability.masters-and-order"] = new(
            "Checks for missing masters and plugins that load before their masters. Either can prevent Skyrim from loading.",
            """
            Every plugin lists the other plugins it was built on top of, called its masters. The game will not load properly if a master is missing or loads after a plugin that needs it.

            This check reads each plugin's list of masters and puts the load order through the same rules the game follows. It refuses an order where a master is missing, where a plugin loads ahead of one of its own masters, or where an ordinary plugin sits above a master file. SkyWright checks your load order without the ticked mods and again with them, so a problem the mods bring in shows up as a difference.

            While it reads the order it also takes stock of what the ticked mods contain: which kinds of game data they change, which areas of the world they place things in, where their doors lead, and which scripts and models they use. The other checks use that stock-take to decide where to look.

            A clear result means the plugin order passed these checks. Skyrim can still fail to load for other reasons.
            """),

        ["geometry.navmesh-ownership"] = new(
            "Finds navmesh edits that another mod overwrites, and broken links between navmeshes. It does not check whether an NPC needs the lost ground.",
            """
            Each area's navmesh is one record, so when two mods edit the same record, only the later one in the load order counts. If the later mod was not built with the earlier one as a master, the earlier mod's work is lost: a mod that cut a walkway around its new market stall loses it when another mod's navmesh for that street wins.

            The check reads, for every navmesh, which plugins changed it and which one wins, and measures how much walkable ground only the losing version had. A plugin that carries a navmesh along unchanged is not counted as having edited it.

            It also reports navmeshes a mod deletes or empties, links into a neighbouring navmesh that point at a part the neighbour no longer has, and navmeshes left above or below the ground because another mod moved the terrain. Clashes between the base game's own files are not reported.

            The overwrite is measured. Whether anyone needs the lost ground, or gets stuck without it, is not checked here.
            """),

        ["geometry.object-overlap"] = new(
            "Finds objects one mod placed or moved into another mod's objects. Inspect the overlap to see whether it is visible or intentional.",
            $"""
            The unmodded game is full of deliberate overlaps, like a rock sunk into a hillside, so the check looks only for overlaps between mods that were not made with each other in view.

            It tests the visible surface of each object present when the area loads, at its real position, turn and size, against its neighbours' surfaces.

            For each overlap it finds the last plugin to place, move, turn or resize either object, or swap its model, and rebuilds the scene without that change. If the overlap was not there before, or is now more than 4 units deeper, that mod caused it. It is listed unless the other object comes from one of that mod's masters, where its author could see it. Each finding says how deep the objects reach into each other. The deepest come first, and those that barely touch, 4 units or less, come last.

            It compares buildings, scenery, trees, plants, furniture, doors, containers and activators. Doors and containers are judged closed, as they stand when the area loads; one that starts open is not judged. Items you can pick up, and lights, belong to the {Named("geometry.placement-contact")} check.

            An overlap is a measurement, not a verdict: in the game it may be hidden or harmless. Objects whose models cannot be read are counted as not judged.
            """),

        ["geometry.placement-contact"] = new(
            "Looks for objects left floating when another mod moves or removes their support, and for small items left sunk inside something.",
            $"""
            Nothing in the game's data says that a plate sits on a table or a lantern hangs on a wall, so the check works it out from the shapes.

            For every placed object that a mod moved, turned, resized, sent to another area or removed, it rebuilds the scene as it was without that mod and finds what was touching the object there: things resting on it or fixed against it, judged by their solid shapes. Then it looks at the same things in your load order. A thing with nothing left within 4 units is floating where its support used to be.

            Fixed objects are always listed. A loose item such as a cup or a book is listed when it lost its only measured support and nothing was measured beneath it within 128 units, or when a quest uses it. Where a loose item ends up depends on the game's physics, which the check does not predict. Something that already floated before the mod made its change is not counted against it.

            Loose clutter never counts as holding up a fixed object, and outdoors the ground counts as a support. An object or ground it cannot read is counted as not judged, and stays unconfirmed on a recheck. An item you can pick up, or a light, left more than 4 units inside something by another mod is listed here as sunk, where the mods place it; physics may move a loose one. Every other kind of sunk object is left to the {Named("geometry.object-overlap")} check.
            """),

        ["loadability.dangling-references"] = new(
            "Finds links to records missing from the installed version of another mod, such as a patch that expects an older version.",
            $"""
            A record often uses records of other plugins: a character's race, an item in a container, a door's destination. When the plugin it points into does not have that record, the game finds nothing there. A patch made for another version of the mod is one way this happens.

            The check reads the links of every record in your load order and lists a record only when it is in one mod's plugin, the record it uses belongs to another mod's plugin that is loaded but does not have it, and one of the two is in a mod you ticked. It looks at the copy of the record the game uses, so a link a later patch already replaced is not listed. A plugin in the game's Data folder or in MO2's overwrite counts as a mod of its own.

            It does not list links in or into the game's own files (Bethesda's and Creation Club's), links within one plugin or one mod, or links into a plugin missing from the load order, which the {Named("loadability.masters-and-order")} check reports. This check is off by default because it has yet to find a confirmed conflict between mods.
            """),

        ["loadability.missing-assets"] = new(
            "Finds missing meshes, textures and other files hidden by another mod's archive of the same name.",
            """
            The game loads only one archive of each name: when two mods ship an archive with the same name, the copy from the mod with the higher priority is the one used, and every file in the other copy is gone in game. A record that uses one of those files then finds nothing.

            The check reads each record a mod you ticked changes, as the winning plugin has it, and the files it uses, and asks whether the game finds each file. For a file it does not find, it asks again with only that plugin's own mod and the mods it was made with enabled. If none of them has the file, the mod simply does not ship it (or a mod it needs is not installed), which is no clash: the check's own line names the files. If one of them has it in an archive, the file is listed with the mod whose archive of that name wins. It looks the same way at every plugin whose archive a mod you ticked replaces, even when that mod has no plugin.

            Files the game finds, records of the game's own files, and archives that could not all be read are not listed. This check is off by default because it has yet to find a confirmed conflict between mods.
            """),

        ["records.contested-fields"] = new(
            "Finds record changes lost when a later plugin overrides an earlier plugin without listing it as a master.",
            $"""
            When two mods change the same record, the game uses only the version of the plugin later in the plugin load order, every field of it, whatever the mods' priority in MO2: a mod made without the other carries the values it was made with, and the other mod's change is gone in game.

            The check reads every record a mod you ticked changes that another mod's plugin also changes. It compares each copy that does not win with what its plugin was made with, to find that mod's real changes, then with the copy that wins. A change is listed when the winning value differs, the two plugins are in different mods, and the winning plugin does not list the other among its masters. The row says whether the winning mod changed the value itself or carries an older one. When the plugin that loads last only copies another mod's value, that other mod is named. An object is one row, however many of its fields changed.

            Position, rotation and scale stay in record details; the physical checks report problems such as an intersection or lost support.

            Positions less than half a unit apart count as the same, and so do file paths that differ only in letter case. How a loose item last came to rest is not compared. Changes within one mod, the game's own files, cells and navmesh are not listed; quests, dialogue and form lists are the {Named("records.registration-and-dialogue")} check's.
            """),

        ["records.cell-attributes"] = new(
            "Finds changes to cell settings such as lighting and water height lost when a later plugin overrides an earlier plugin without listing it as a master.",
            $"""
            A cell's own record holds its lighting, water, music, flags and encounter zone. When two mods change the same cell, the game uses only the version of the plugin later in the plugin load order, so a mod made without the other carries the cell's settings it was made with and undoes the other mod's.

            The check is the same as the {Named("records.contested-fields")} check, on cells: it lists a setting one mod changed whose winning value is another mod's, when the two plugins are in different mods and the winning plugin was not made with the other one. It looks both ways, says whether the winning mod changed the setting itself, compares values as the game reads them, and does not list changes within one mod or in the game's own files. A cell's occlusion data and height map, which the editor rebuilds from the cell's objects and land, are not listed.
            """),

        ["records.registration-and-dialogue"] = new(
            "Looks for form list entries and changes to quests, dialogue, locations or packages that a later plugin undoes.",
            $"""
            A form list is a list of items that scripts and conditions check, such as the keys a lock accepts or the ingredients a recipe takes. When two mods change the same list, the game uses only the copy of the plugin later in the plugin load order, so an item the other mod added is gone in game unless the winning copy holds it too.

            The check reads every quest, topic, scene, form list, location, story-manager node and package a mod you ticked changes that another mod's plugin also changes, with the same rule as the {Named("records.contested-fields")} check: a change is listed when the two plugins are in different mods and the winning plugin was not made with the other one. A form list is read item by item: each item one mod added that the winning list lacks, or removed that it still holds, is its own row, and when copies of the item remain the row says how many.

            Script properties left unfilled and dialogue lines with text the game cannot show are one mod's own, so they are counted, not listed. The order of a topic's lines between mods is not checked.
            """),

        ["geometry.load-door"] = new(
            "Finds load doors that no longer lead back, or whose arrival point was left behind when another mod moved the door.",
            """
            A load door records the door it leads to and the point where you arrive. Both can stop fitting the other side when two mods change the two ends of one passage.

            Return link: the door you come out of led back with the records the first door's mod was made with, and with your load order it leads somewhere else, leads nowhere or was removed. Doors made to work one way are left out.
            Arrival point: one mod set the point for where the far door stood, and another mod now stands that door more than 64 units from there, in any direction. Which of the two loads later does not matter.

            When a later plugin only carries a change on, the row names the mod that made the change and shows the plugin beside it. A plugin made with the other mod is taken to know about it, and is not listed against it. These are differences between records: where the game finally stands the player is unconfirmed, because it can adjust an arrival.
            """),

        ["environment.occlusion"] = new(
            "Looks for outdoor objects an occlusion plane may hide from view. Confirm each result in game.",
            """
            An occlusion plane is an invisible sheet that tells the game not to draw what stands behind it. The search looks for a plane from one mod hiding an object from another, in outdoor cells the ticked mods changed. It shows camera angles where part of the object may disappear, even if the difference is one pixel.

            Three cases are left out, because two mods did not make them together: planes the base game placed and no mod changed, objects of the base game that no mod changed, and a plane and object from the same mod.

            The search runs for up to two minutes at a time. Choose Continue occlusion search to keep searching the same load order. The report lists what it checked, what it couldn't check, and what remains. Other places and camera angles may still have problems.

            Open a result to preview the camera angle where the object may disappear. You can inspect this view without editing the scene. The preview shows fixed outdoor objects. It cannot reproduce changes from a quest or saved game. To try the check on its own, open scan Details.
            """),

        ["environment.lighting"] = new(
            "Looks for lights left without a visible source, blocked by a wall or no longer reaching a surface when mods are used together.",
            """
            The check reads your load order four ways: the files the ticked mods need, the ticked mods on those files, the rest of your load order on those files, and everything together. It lists only what the two sides make together. A problem one mod makes by itself is not listed. One that could not be read with one side alone is shown as not judged.

            A light sits at its source when something that gives off light (a flame, an ember, a glowing lamp) is within 64 units; any object with such a part counts. A light left with no source had one that another mod removed, disabled, moved away or replaced with an unlit one; the row says how far the nearest other one is. A light behind a wall is one whose rays mostly meet the back of a surface, read from 64 rays when at least 8 hit something. Ground another mod raised over a light counts too. A light set to start off is left out, because the records do not show when it turns on.

            Some kinds are counted, not listed, until they have been checked in the game. So is the number of lights on one surface.

            Base Object Swapper is not applied. Where a swap file changes an object, the lights that object could affect are not judged, and the rest of the cell still is. Whether a listed light looks wrong in the game is not confirmed for every kind.
            """),

        ["geometry.fixture-empty-space"] = new(
            "Looks for racks, shelves and other fixed indoor objects left unsupported when another mod moves or removes the room around them.",
            $"""
            The {Named("geometry.placement-contact")} check asks whether the one thing an object rests on was moved. That misses a weapon rack still held up by its neighbours when the whole room around it has gone. This check follows the contacts instead.

            Starting from each such object, it collects everything touching it, then everything touching those, one by one, including the weapons a rack holds. It asks whether that group used to reach a floor or wall that a later mod removed or moved, and whether it now reaches no floor or wall at all. If so, the group is left in empty space.

            A floor or wall here means a solid, fixed building part at least 64 units (a little under a metre) across that the object's own mod did not make; parts from the base game always count. That size is a chosen setting, not something measured in the game.

            It works indoors only, because the outdoor ground is not read. Objects fixed in place that appear only after a quest switches them on are judged by the {Named("state.conditional-geometry")} check. Racks left in empty space have been seen in the game, but no single result of this check has yet been confirmed in the game on its own.
            """),

        ["geometry.declared-dependencies"] = new(
            "Finds linked objects that a later mod moved apart or removed from the pair.",
            $"""
            A few placed objects carry a written link to another one: an object that appears and disappears together with a marker (its enable parent), an object linked to another for the game's scripts or characters, or an object that sets off another when it is used (its activate parent). Those links are the author's own statement that two things belong together.

            The check finds every such link between two solid, physical objects, using the history of which mod placed and moved each one. It compares the pair as the link's author saw it with your load order, taking into account whether each object is really switched on when the area loads. If the object it is linked to moved or vanished while the linked object stayed put, the pair is reported as left behind.

            So far this check has found nothing on the load orders it has been measured on. Most things that rest on other things carry no link at all, which is why the {Named("geometry.placement-contact")} check works from the shapes instead. A clean result here says nothing about objects without a link.
            """),

        ["geometry.bos-overlay"] = new(
            "Shows how Base Object Swapper rules can change which objects appear and where. Random swaps are shown as one possible choice.",
            """
            Base Object Swapper lets a mod replace or adjust objects without editing the game data. A short settings file says, for example, "show this tree instead of that one" or "move this lamp a little". So the game data alone no longer tells you what stands in the world.

            This check finds every swap settings file the game would read in your load order, in the order the game reads them, and reads each line the way the framework does. It then works out, for every placed object, which object the game will finally show and where it will stand, and reports which settings files were read and how much they change. Where a line picks at random between several options, the first is used and the choice is counted. Lines it cannot read as written are reported, never silently skipped.

            Checks that support swaps use these same rules. On its own this check judges nothing as a conflict, and what the framework does beyond its written settings is not measured. It runs only when some mod in your load order has swap settings.
            """),

        ["geometry.route-cut"] = new(
            "Flags objects that may block an NPC's path. Check the route in game.",
            """
            The check looks at the areas the ticked mods place objects in, and at the walkable-floor map the game's characters use to find their way (the navmesh). Around each solid object the mods place, it works out the natural line a character would walk along that stretch of the navmesh, and the width and height of a character's body.

            Tests in the game showed that characters walk straight on when their line is clear and stall against an object that cuts it, rather than hunting for a way around. So an object that cuts the line with less than 48 units (about two thirds of a metre) of open space beside it is rated blocked. One that cuts the line with more space beside it is rated likely blocked, because characters got past such objects only about half the time. An object beside the line, not across it, is noted as clipping. Doors and objects that get pushed aside are left out, and open ground with no clear line to test is noted as untestable.

            It judges one object at a time, so several objects that block a way only together are missed, and slopes are not taken into account. SkyWright shows the blocked objects as places to check in the game, not as findings.
            """),

        ["functional.quest-alias-split"] = new(
            "Looks for a quest's characters or objects that another mod moved apart or deleted.",
            """
            A quest refers to its characters and objects through named roles, and its marker follows whoever fills a role, so moving one on its own breaks nothing. What can break is an arrangement: two characters who share a scene, or a character whose quest routine targets another role.

            For each pair, the check takes the positions set by the plugin that last changed the quest's roles (or by its masters) and compares them with your load order. A pair counts as split if the two stood in the same interior or outdoor world within 600 units (about eight and a half metres) and are now in different areas, or are more than 600 units and more than three times as far apart.

            Characters walk around, so a character is judged only when their routines keep them near where they were placed. A routine that names a role only as the place to go is not read as a pair.

            It also lists a quest's object that another mod deletes, and an object a quest objective points at that stayed behind when another object of the quest was moved away. Nothing it reads says those two must be together, so look at whether the object still makes sense there.

            Many roles are filled only while you play, so the check says how many pairs it could not assess and why. It does not test whether the scene still plays out in the game.
            """),

        ["state.switch-census"] = new(
            "Lists enable markers, the objects they switch on or off, and any scripts or quest stages found to control them.",
            $"""
            Many places change during play. A quest finishes and a burnt-out house is replaced by a rebuilt one, or a camp appears after a certain conversation. The game does this with a marker object: every object tied to the marker (its enable parent) appears or disappears when the marker is switched, and some are tied the other way round, so that as one group arrives another leaves.

            The check finds every such marker, follows the ties (including chains of markers) to list both groups and the areas they reach, and notes which plugin placed the marker and each object. Then it looks for what can flip each marker: a script setting or quest role that names it. It turns that script back into readable form to see whether it switches the marker on or off, and from which quest stage, scene or event. Each switch is marked as triggered, "linked, no switching call found", or unknown.

            This is an inventory, not a verdict; its list is what the {Named("state.conditional-geometry")} check works from. Switches flipped by the console, by script extender (SKSE) plugins or by scripts it cannot follow are listed as unknown, never ruled out.
            """),

        ["state.conditional-geometry"] = new(
            "Looks for objects crossing each other, losing support or blocking paths after a quest or script switches them on or off.",
            $"""
            The other checks of placed objects look at the world as it is when an area first loads, so objects a quest or script switches on later are invisible to them. This check takes the list from the {Named("state.switch-census")} check and, for each switch, builds the world as it would be with that switch flipped. Then it runs the checks on the objects that arrive or leave.

            For example, a wall that appears during a quest can cut through a table. SkyWright compares the visible surfaces of both models in their placed positions. A barrel that fits freely inside an arch can stay there. A missing mesh or a position set by animation can prevent the comparison. A single problem can list several quest stages. The check also looks for missing supports, obstacles on walking routes and fixed objects left in empty space indoors.

            SkyWright runs it only in a thorough run, which checks every switch on its own and every quest stage that flips several switches at once. Cases it cannot set up, such as a loop of switches, are listed as not assessed. Characters a switch brings in are never reported as problems. The path check looks at each object alone, although in the game a group of objects switched on together has blocked a room that no single one of them blocked.
            """),

        ["environment.water-boundaries"] = new(
            "Flags missing water or changes in water height or type at cell borders. Check the river or shoreline in game.",
            """
            The outdoor world is divided into square cells, and each cell's data says what water it has: its height, its type and how it flows. A mod that changes a cell for some other reason, such as adding a lamp, carries its own copy of that water data. If the copy is old, it can quietly put back outdated or default water.

            For every outdoor cell, the check follows the water and the ground through your load order. It reports missing water where water showed above the ground and no longer does, because a mod turned it off, moved it under the ground or raised the ground over it. It reports a seam where two neighbouring cells both have water, the height or type differs, and the water shows at their border. Mismatches the base game already has are left out. Each warning names the mod whose change caused it. A later mod that only copied the change is not blamed.

            Water inside buildings is not checked. Cells and borders whose water height or ground could not be read are counted as not assessed.

            These are candidates. The check does not look at the water in the game, and none of its seams has yet been confirmed as visible there.
            """),

        ["environment.land-seams"] = new(
            "Flags height differences at cell borders where you might see a step or crack in the ground.",
            """
            The game stores each outdoor cell's ground as a grid of heights, and the last row of one cell is meant to match the first row of the next. When two mods reshape neighbouring cells differently, or one mod reshapes a cell without matching its neighbour, the two disagree and the ground shows a step or a crack.

            The check compares every pair of neighbouring cells along their shared edge, and records the largest difference and how many points differ by more than a small allowance. Then it follows that edge through your load order and names the mod whose ground heights made the step. A later mod that only repaints the ground is not blamed. If that mod fits the neighbour it was made for, the step comes from the two mods together, which is the kind a compatibility patch fixes. Steps the base game already has are left out unless a mod made them larger. Ground that cannot be read is counted as not assessed. The check does not look at textures.

            A seam is a mismatch in the data. It may be hidden under a rock or somewhere nobody walks, and none has yet been confirmed as visible in the game.
            """),

        [AccessRows.NpcCheckId] = new(
            "Asks whether an NPC who could walk to a chair, bed or other indoor object and use it before a change can still do so after it. A warning names the change that stops them.",
            """
            NPCs find their way over the navmesh, a map of walkable ground, and need room for their body on the way and where they step up to an object. The check follows that ordinary walk twice: in your load order without the ticked mods, and again with them. An object NPCs could walk to and use before, and cannot now, is a loss.

            For each loss it undoes the changes on the way, alone and together, until the walk is open again. What had to be undone is the warning, and everything else the same change blocks is listed under it, so one wall in front of twenty chairs is one warning.

            A warning means the walk is blocked. In some tests in the game, Skyrim itself moved an NPC past the obstacle in a single frame and the NPC then sat down. The check still counts that walk as blocked, because the NPC did not walk it.

            "Not settled" means the check could not measure the whole walk, so it says neither blocked nor clear. The reason is listed with the object: a model that could not be read, for example, or a gap so close to an NPC's width that the tests in the game do not say whether one fits.

            Outdoor objects are not measured. The results have not yet been confirmed in the game on a real load order.
            """),

        [AccessRows.PlayerCheckId] = new("This check is not part of this version of SkyWright.", ""),
    };
}
