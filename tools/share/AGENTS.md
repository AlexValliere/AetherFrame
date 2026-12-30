# AetherFrame for AI agents

AetherFrame shows Final Fantasy XIV outfits (Penumbra packages, `.pmp`) in the real
game engine, without logging in to the game. `pictures.cmd` in this folder is made
for you: it dresses a character in a package, takes pictures, measures the fit and
prints the files to look at. It opens no window, doesn't take the keyboard, and
never changes the package, the user's saved outfits or the game.

Updates replace this file. Keep notes of your own in `CLAUDE.md` or another file, which
updates leave alone.

## Rules

- **Look at the pictures.** Open each sheet that is printed, then the full-size
  pictures of what matters. A number without its picture is not a result.
- **Never close the game, the studio or another picture run.** AetherFrame doesn't take
  one of the two places that FFXIV has on a PC, so none of them keeps another from
  starting. When the user is playing, start one run at a time: the game needs memory too.
  Task Manager may show “FINAL FANTASY XIV” for both, but the **Process name** column and
  the **Details** page normally show `aetherframe_engine.exe` for AetherFrame's engine.
- **Two runs at a time, each with a folder of its own.** More wait for their turn, and
  say so. Put several checks in one run with `--jobs`: they share one start of the
  engine, and another run can work beside them. Each engine takes about 5 GB of memory,
  the studio's too, so start only one run on a PC that has little left.
- **Updating is the user's choice.** When a run says that a newer version is available,
  tell the user what is new and how much it downloads, and ask. See [Updates](#updates).
- **Don't open `AetherFrame.exe` for a check.** That is the user's window. Everything
  below works without it.
- **The user decides whether an outfit is good.** Say what you checked, in which poses
  and from which sides, and what you did not check. Pictures here don't replace a look
  in the game.

## Start

The user must have run `Setup.cmd` once. Then, from any folder, in PowerShell:

```powershell
$af = "C:\path\to\AetherFrame\pictures.cmd"
& $af "out\first" "my-outfit.pmp"
```

The first word is the folder for the pictures, then come the packages to wear, then the
options. A package can also be the folder of an installed mod. Without a package, the
pictures show the character alone. Paths start from the folder you are in.

This takes about a minute and saves 24 pictures: standing, sitting on a chair and on the
ground, running and sprinting, from four sides. It prints one or more `sheet N.png`, each
with up to twelve small pictures. The full-size pictures are beside them, named after the
moment and the view, such as `Sprint 14, front hips.png`.

- Give each run a new folder, so that old and new pictures don't mix.
- The exit code is 0 when everything worked and 1 when something failed. The reason is
  printed. Allow at least five minutes before you stop a run. One that says it waits for
  its turn needs longer: it starts when one of the two others ends.
- **A wrong name lists the right ones.** To see all places, dyes, moments, poses or haircuts
  of this version, ask for one that doesn't exist: `& $af "out\names" --place ?`. Names are
  checked before the engine starts, so this takes a second or two.
- `pictures.cmd` alone prints every option.

## Which check answers which question

| Question | Options |
|---|---|
| Does it look right? | none, or `--moments` and `--views` |
| Which piece is this? | `--materials Real Parts` |
| What's under this pixel, including behind the front piece? | `--what 490 490 480 545` |
| Does the tail cut through the back? | `--views "back hips" --materials Real Clipping` with the tail shown |
| Where is each bone and how far has it turned? | `--bones` |
| What did my change do? | `--before old.pmp` |
| Can I reuse earlier pictures? | `--compare-with out\earlier` |
| Does skin come through the cloth? | `--materials Real Clipping` |
| Does it at any moment of a whole movement, however far? | `--through Run Sprint "Run left"` |
| How do clothes with physics hang at 60, 90 or 144 pictures a second? | `--rate 144` |
| Does skin show between two sewn edges? | `--materials Real Gaps` |
| Does one layer of the clothes come through another? | `--materials Real Cloth` |
| Is a piece inside out, or is there a hole? | `--materials Real Backs` |
| Which triangles meet there? | `--materials Clipping --source peak` |
| Which triangles meet at each spot in the same picture? | `--materials Clipping --source all-spots` |
| Does a collar or hem fit all the way round? | `--list-meshes`, then `--openings top.1.1` |
| How does one shoe look in every pose? | `--views "45 left foot" "90 left foot" --hide right` |
| How much room is under the cloth? | `--materials Clearance` |
| Did my fix break another pose? | `--before old.pmp --regression --repeat 2` |
| Do two pieces of the garment touch? | `--list-meshes`, then `--layers A B` |
| Does a pose put a kink in this strap? | `--list-meshes`, then `--bend A` |
| Is the surface smooth? | `--materials Mirror`, or `--sweep 24` |
| How do the dyes look? | `--dyes "Jet Black" "Snow White"` |
| Does it fit other bodies or faces? | `--bodies all`, or `--faces all` for head gear |
| What does the package contain? | `--list-meshes` |
| It is finished: how do I show it? | `--showcase` |

## Choosing what to see

**Options of the package.** `--options "Fit=Tight" "Sleeves=Long"`, written `Group=Option`.
Give `--options` once, with all choices after it. To tick several checkboxes, name their group for each:
`--options "Extras=Bow" "Extras=Belt"`. `"Extras="` turns off all checkboxes in Extras. Single-choice groups take exactly one option. Groups you leave out keep the package's defaults.
A wrong name lists the right ones.

**Every choice.** `--every-option` repeats the run for each combination in the packages you
name. It tries each single choice and every subset of checkboxes, including none. Each run
gets a folder named for its choices, with a stable ID and the full selection in `options.json`.
The command warns when it skips an unsupported group such as Imc. With `--jobs`, use the flag on one line or
before `--jobs` for all lines. Groups given in `--options` stay fixed. For example,
`--every-option --options "Sleeves=Long"` tries all the other choices with long sleeves.
The packages on a line need distinct group names for this. Hold more groups fixed if
there would be over 1,024 runs per line.

**Dyes.** `--dyes "Wine Red" "Pure White"` sets the first and second dye.

**Moments.** `--moments Idle "On a chair" "On the ground" "Run 5" "Sprint 4" "Sprint 14"`.
A moment is an animation and a frame, 30 a second, counted from 0. Others include Walk, Jump,
"In the air", Kneel, Bow, Stretch, "Pose 1" to "Pose 6" and the dances, and "Walk left", "Walk right", "Walk back",
"Run left" and "Run right", which bend the waist and the neck as nothing else does. "Turn left" and "Turn right" loop.
The recorded names `standing idle`, `jump start`, `jump in the air` and `jump landing` also work in moments and regression suites.
Filenames use `Idle`, `Jump`, `In the air` and `Landing` respectively.
Animations that play once need a frame number. These are `Jump`, `In the air`, `Landing`, `Kneel`, `Bow`, `Clap`,
`Chuckle`, `Stretch`, `Dance`, `Run start` and `Pose 1 start` through `Pose 6 start`. Use `--moments "Pose 1 start 28"` for
the way into Pose 1, `--moments "Stretch 60"` or `--moments Stretch --frames 55 65`.
Without a number the line fails validation. Use `"Stretch 0"` for the starting pose. Loops such as
`Run` still start at frame 0 when given by name alone. Frames must fit the clip for **each** wearer,
even on loops. `--check` shows the ranges. A length marked “not checked” couldn't be read from
the benchmark and is left to the engine.
The sheet says at the top of each picture which frame it shows. Where that isn't the one you asked for, the run prints a `Note:`.
Read the notes and warnings again at the end or in `<folder>\notes.txt`. With `--jobs`, this file lists them by job in the common folder, for the jobs whose folders exist.
It includes failed jobs and incomplete measurements. Retrying one job preserves the other jobs' notes.
Mesh listings leave the file alone. If an editor prevents saving, read the console summary.
If the length couldn't be checked beforehand, a frame past the end still stops the capture with
`--source`, `--openings`, `--layers`, `--bend`, or Clipping and Clearance pictures kept with `--keep-fit`.
`--moments Sprint --frames 10 15` takes every frame from 10 to 15 and writes their exact
times in `timeline.json`. Clothes with bones and physics of their own need `--rate` with it.
Open `frames.html` beside the pictures to play them at real, half or quarter speed, switch views
or sides of `--before` at the same frame, or untick Repeat to watch once. The player skips Gaps
pictures, and there is no page with Gaps alone, `--through` or `--sweep`. With `--render-scale 3` the browser skips many
pictures at real speed: play them slower or step through them, or take the scan at scale 1.

**Rate.** `--rate 60`, `90` or `144` moves the character as the game does at that many pictures a second. Loose clothes and hair hang
differently at each. Without it a step is 1/30 s and the physics take a rate that is too high, which matters for skirts with
bones of their own. Compare only pictures of the same rate. `run.json` names it.
A package's edit of the game's extra skeletons (`Est`) isn't used. For a hat or a top a `Note:` says so, for hair and faces
nothing does. The edit has to match the race and sex of the worn model. A female Miqo'te can wear a female Midlander's model.

**Views.** `front`, `left`, `back`, `right` or an angle such as `45` or `320`. Add `Face`,
`Shoulders`, `Chest`, `Hips` or `Feet` to come closer, as in `--views "front hips" "320 hips"`, `Wide` to see more of
the place from further away, or `Low` for a camera near the ground.
In dances, in "Run left" and "Run right", or when judging a strap or neckline, add `with chest` or `with hips`
to turn with the character, as in `--views "front Shoulders with chest" "back hips with hips"`.
The camera stays upright. `front` is 15° off the front of the chosen part, and `"90 with chest"` sees its left side.
The log gives the turn for each moment. Both sides of `--before` use the same angles.
Use these words on full-body pictures only, outside regression suites and without saved cameras or single-foot views.
Skirts and trousers need `hips`; the whole figure is too small to judge a hem.
For shoes, `left foot` and `right foot`, after an angle as in `45 left foot`, go along with that foot, so
the shoe is in the picture in every pose. The cuff of a tall boot can be outside it. `feet` stays under
the hips and often holds no shoe when the character sits or runs.
`--camera <yaw> <pitch> <distance> <x> <y> <z> [follow]`, in degrees and millimetres from the
feet, points anywhere: `--camera 0 2 230 0 1098 95` is close to the waist, from the front. With `follow left foot`
or `follow right foot` at the end, `x y z` is a point of the resting model instead: to the character's left, up and
forward, in millimetres. For the right foot `x` is negative. The camera looks at that point wherever the foot takes it. Blender's (x, y, z) in metres is 1000x 1000z -1000y.
`--lens 14` looks through a longer lens from further away and shows as much (`Wide`, `Low` and views kept from them keep their own). Use it to compare
proportions with a product photograph: up close, the near end of a boot is drawn a third larger than the far end.

**Poses.** `--pose "Left knee up" "Arms up" "Bend forward"`, or turns of single bones in
degrees: `--pose "j_asi_a_l -70 0 0, j_asi_b_l 20 0 0"`. Bones that the clothes bring work
too, such as `j_ex_top_a_l` for some sleeves. If the character lacks a bone, the run lists the ones there are.

**Bones.** Add `--bones` to save a `.bones.json` beside each full-size PNG, including inspection
originals. For example, `--moments "Kneel 40" --views front --bones` gives `Kneel 40, front.bones.json`.
Read the actual `Clip`, `Motion` ID, `Frame` (from zero at 30 fps), `Count` and `Seconds`.
In `Bones`, each `Name` has a `Position` in metres, a `Rotation` quaternion (x, y, z, w) and a
`Scale`, after physics and poses. These are from the character's root, X left, Y up, Z forward.
The resting pose is absent. Use the mesh's bind transforms when posing it, then multiply each
finished vertex component by component by `CharacterScale` for height. Scaling only the bone
positions leaves the offsets wrong. Use `Partial` and `Index` to distinguish repeated
names. `Parent` and `ParentIndex` are local to the partial (null at its root). The body is partial 0.
No `--keep-fit` is needed.

**Character.** Pictures show the character that the studio shows, at first a female Miqo'te.
`--character` takes a name from the studio's Character list, or a file saved by the game's
character creator, such as `FFXIV_CHARA_07`. Anyone but a female Miqo'te wears only the head
gear, unless you add `--full-body`, which works for female Hyur, Elezen, Miqo'te, Au Ra and
Viera. `--haircut 1` gives short hair that leaves straps and collars free. `--hide-tail` clears the
view of the back while a Body item is worn. With `--every-option`, a combination without a
Body item on either side keeps the tail visible and gets a note. `--wet Rain`, `Waist-deep` or `Soaked` makes the character wet.

**Feet.** Shoes raise the character as far as their `heels_offset` says. A foot model without one whose sole ends 15 to 35 mm above the
ground at rest counts as bare feet or socks: the character comes down until the sole touches the ground. In the game such feet
hover there without SimpleHeels. A shoe that hovers or sinks by another amount shows as in the game, so look at the ground under new shoes.

**Design.** `--design "Evening"` shows a look that the user saved in the window: its character, gear,
outfits, options and dyes. It reads each package again from where it was, so name no package if
you want to see a new build with the user's own choices. A package that you name takes the place
of the design's outfit of the same name. `--options` and `--dyes` only reach packages that you name,
never the design's own outfits.

**Place and light.** `--place Studio` is the default, even and quiet, and the right one to
compare in. Outdoors, `Savanna`, `Meadow`, `Forest` and `"New Gridania"` show an outfit as
players see it. `Lake` and `"Golden Gallery"`, both with a `--time` of day, and `Salon` are for beautiful pictures. `Stripes` shows
the shape of shiny surfaces. `--light 90` turns the light. For pictures to show, `--render-scale 2` or `3`
takes them larger and `--landscape` takes 16:9. In the Winter Garden, under the Eclipse, in the Sun Court, in Neon Rain and at the Lake, `--showcase` needs 5 to 6 GB of
graphics memory, and about 10 GB with `--render-scale 3`. The mirrors of the Golden Gallery need more: about 1.9 GB, and 1.2 GB for each million dots.
Its `--showcase` pictures of 2048 × 2560 need 8 GB, so a card with 12 GB, as Windows and other programs keep a part. With `--render-scale 1` they need
3.4 GB, so a card with 8 GB. `--render-scale 3` is too much for a card with 16 GB. When the pictures may not fit, a note says so as the run starts, and the run
goes on. Then choose a lower `--render-scale`, or another place such as the Studio if it is 1 already.

**To show a finished outfit.** `--showcase` takes pictures for its release: in the
`"Winter Garden"`, a glass house at dusk, through a camera's lens that leaves the background soft,
2048 × 2560 pixels large, from the front, half from each side, from the back, and closer. The
character turns there and the camera stays, so the best side of the place is always behind the
outfit. `--showcase Eclipse` does this in a darker place: a black, wet stage under an eclipse that fills the
sky, with petals and mist. It suits black, metallic and shiny outfits, as their edges catch the ring's light. One more
picture, `front wide`, has the whole ring.
`--showcase "Sun Court"` does it in warm light: a desert court at sunset, with a round opening behind the outfit and a pool around it.
It suits light, coloured and warm outfits as much as black ones. Two more pictures, `front wide` and `front low`, have the whole
opening, and the low one shows it a second time in the water. With `--light 180` the character's shadow falls on the wall behind.
`--light 342` has the sun itself in the opening, best with `front wide` or `front low`, `--light 90` the stair and `--light 270` the desert.
With `--full-body` or `--bodies`, give `--lens` 16 or more there: through a longer lens the camera stands in the wall behind it.
`--showcase "Neon Rain"` does it at night: a small square in a neon street in light rain, with the signs in the puddles. A nearly white
light from the front keeps the outfit's own colours, and pink and blue light from behind draws its edges. It suits black, white, shiny and see-through
outfits. `front wide` and `front low` are there as well. `--light 90` has the noodle bar behind the outfit, `--light 180` the bright tea bar and
`--light 270` the big screen. Rain, steam and the rings on the puddles stand still in a picture, and the same view always has the same.
With `--full-body` or `--bodies`, give `--lens` 18 or more there, for the same reason as in the Sun Court.
`--showcase Lake` does it outdoors, on a wooden jetty in still water, with a cherry tree in blossom. It has five times of day:
`--time Morning` is soft and misty, `--time Day` bright and clear, `--time Sunset` warm, which it is unless told otherwise, `--time Evening` blue with
the lanterns lit, and `--time Night` dark under the moon. For all five, use `--jobs` with a line for each, as in `night --time Night`. Compare two versions of an outfit only with the same `--time`. `front wide` and `front low`
are there as well. `--light 37` has the cherry tree behind the outfit, `--light 292` the island and `--light 180` the woods. Water, petals and
leaves move in the window. In a picture they stand still, and the same view always has the same.
`--showcase "Golden Gallery"` does it in a palace: tall windows with silk curtains on one side, old mirrors on the other, a painted ceiling, chandeliers,
polished parquet, and a formal garden outside. It suits gowns and other elegant outfits, embroidery, gold and silk. It has the times of the Lake:
`--time Morning` has a low, pale sun, `--time Day` a high one and blue sky, `--time Sunset` a golden one with sunbeams in the haze, which it is unless told
otherwise, `--time Evening` has all candles lit, as for a ball, and is blue outside, and `--time Night` has moonbeams on the floor and candles burned low.
`front wide` and `front low` are there as well, with the whole length of the gallery and its great window. `--light 80` has the windows behind the outfit,
`--light 180` the doors and `--light 250` the mirrors. They show the character from behind, so one picture has the front and the back of an outfit. The
reflection stands beside the character. Take `front wide`, `front low` or `--landscape` for it, as the other upright views cut it off:
`--showcase "Golden Gallery" --light 250 --views "front wide"`. The mirrors are old and a little dull, so judge the back itself in a view from the back. Through a
longer `--lens`, the character hides more of the reflection.
`--showcase` is only the usual choice of `--place`, `--moments`, `--views`, `--lens` and
`--render-scale`: give one of them to change it, as in
`--showcase --moments Idle "Pose 1" --views front "40 chest"`. `--views left right` shows the
profiles, and `--landscape` makes a banner. Light and lens are made to please, so check the fit in
the Studio first. The character's shadow on the floor and the walls of these places needs a graphics card with ray tracing (DXR 1.1).

**Materials.** `Real` is the outfit as it is. `Parts` gives each outfit mesh its own colour. `Grey`
shows the shape alone, `Mirror` shows dents. `Clipping`, `Gaps`, `Cloth`, `Backs`, `Clearance` and `Sections` measure.
Several can follow each other: `--materials Real Parts Mirror`. The skin has the studio's
Smooth look. `--skin Game` shows it as the game does, to compare with a screenshot or to judge a
seam between skin and cloth.

**Which pieces.** `--hide top.3.2` hides a piece, `--hide right` all that is worn on the right, with the skin of that arm and leg, and
`--hide sho.right` one shoe. `--only-set 6243` wears only one item of a package that has several.

## Reading the checks

### Before and after

```powershell
& $af "out\change" "new.pmp" --before "old.pmp" --moments Idle "Sprint 14" --views "front hips" "back hips"
```

The new package comes first. The sheets show both versions, cut to what changed. Pictures that
look the same are left out and counted. Changes close to the head don't count, because hair
moves, except in the `Shoulders` view or for head gear.

The earlier package takes each choice it recognises, including combinations from `--every-option`. A group that takes one choice
there keeps its default when none or several fit.
If it recognises none of the requested checkboxes in a group, all its boxes stay off. Use
`--before-options "Fit="` to clear Fit on the earlier package, or `--before-options` alone
to keep its defaults.
Give the same package twice, with different options on each side, to compare two options.

### Compare saved pictures

```powershell
& $af "out\current" --compare-with "out\previous" "out\released"
& $af "out\next" "new.pmp" --compare-with "out\current" --jobs checks.txt
```

The first command compares folders on disk without starting the engine. The second photographs
only the new build. With capture options, give each job a package or share one across the list.
Put `--compare-with` on the command line for the whole list. Match job folders,
filenames and cameras. Check the skipped pictures in the printed `comparison.html`.

It has two lists. **Photographs** are the plain pictures and the originals of the checks, the most
changed first. Expand a row for paired crops, earlier on the left. `comparison.json` gives the
counts and coordinates from the upper left. A pixel has changed when it moved by more than 24 out
of 255 in any RGB channel. Without any, **Slightly different** means that more than 0.25% moved by more
than 8 levels (`TonePercent`): look for another dye or light. **Equal** has less than that. Look at
the whole picture when `UncroppedPixels` is positive.

**Findings** compares the numbers that Clipping, Clearance, Cloth, Backs, Gaps, Sections, Layers and
Bend saved beside their pictures, such as `skin 0 -> 312 px`. It also adds up the places of one fault,
such as the skin of the left leg through the dress, and says which faults are **New** or **Gone** and
which **Grew** or **Shrank**, even when the total stayed, and which skin comes through **Deeper**. A fault of the same size that moved on the same
part of the body isn't noticed: look at the photographs. Two runs of the same files differ a little too:
such differences read **Nearly the same**, and the limits stand under the list. **Partly compared** is not a pass. One side couldn't check what the line names,
such as shoes that are see-through or a cuff that became open work.
Take new pictures of the old build before you compare with a folder from AetherFrame 1.6 or earlier: Cloth finds more since 1.7,
and eyes no longer blink. The same goes for bare feet and feet in socks from 1.9 or earlier: the character stood 2 cm higher.
It also goes for every picture of the Lake from 1.10 or earlier: it is another place now, in other light. `--light 180` and `--light 270` show another side there too.
Pictures of the Lake from 1.11 or 1.12 with `--time Morning` need it too if they aren't `Real`: the sky and the water behind the character have other colours since 1.12.1.
So do pictures of the Lake from 1.12.1 or earlier with `--time Morning` or `--time Night` that aren't `Real`, if `--light` is between 70 and 260, as for the woods at 180: they are less bright since 1.12.2.
A fault in a mesh that the
current picture lacks reads **Not compared** too: see in the photograph whether it is gone. "Only the current check looked at
the tail" means that an earlier version didn't look, so take the old build again before judging. Parts
is left out: compare the photographs of the same views.

A new group in the package gives the folders of `--every-option` other names. They are then paired by
the options that both sides know, and the command says so.

Add `--comparison-masks` to the first capture. New captures with `--compare-with` save masks
automatically. Both masks together exclude hair, tail and shared background such as leaves.
The comparison also reads saved `.fit` files. One mask excludes hair and tail on that side and
counts changes on the character and in the background apart: those on the character rank first, and
lamps or leaves count in the second number. Without masks the whole picture counts.
Check for movement on each unmasked side, and inspect cutouts in the originals. Replacing a
picture clears its old mask, `.fit` and `.bones.json` files.

### A whole movement: --through

`--through Run Sprint "Run left"` reads every frame, each with a lead-in of its own, and takes Real and Clipping pictures of
the three worst frames of each movement, from the side that shows most. A movement without any skin in sight gets numbers and
no pictures: take some yourself then, such as `--rate 60 --moments "Run 3" "Run 8"`. Use it on every skirt and every loose garment: a foot
can come through in a third of a stride and in none of the frames you chose. It takes 3 to 4 seconds a frame at `--rate 60`,
its default, and about 8 at 144. A fault can be there at one rate only.

Skin counts if the way over it from the trunk passes a piece of the clothes that goes on behind it. So it is found however far it
is out, and a leg in a slit, a foot under a hem or a hand beside a skirt doesn't count. An edge that cuts into a leg from the side
counts little until it is in the middle of it: look at Clipping for that. Skin `through an edge of` a piece came through as far as
its hem or slit: a thigh through a short skirt, but also a hem that sinks into a heel, which can look harmless.

Skin that was cut away under the clothes is bridged by straight lines, which are a guess. `Not known for left foot` in the console,
and `Alone` in `through.json`, mean that no line leads there: "No skin came through" says nothing about that foot. Look at Real.

`through.json` has all frames. `SeenCm2` is what one sees from the best side, and `BeyondCm2` the share of it more than 20 mm from
all cloth. `OutsideCm2` is all skin beyond closed cloth, seen or not, and `AtEdgeCm2` what is reached round an edge, rather too small
than too large. `null` with a reason under `NotMeasured` means that nothing was checked. A few square millimetres at an edge or a
seam are usual on tight clothes.

`NotChecked` names what the check couldn't see: a whole piece, as in `dwn`, or a mesh beside others that were checked, as in `top.3`.
`WhyNotChecked` says why, and the console says both. It never sees what is `drawn as glass`: look at Real there. `drawn and counted as skin`
can make a fault of clean cloth. `hidden` isn't in the pictures either. Lace, organza and other see-through cloth is checked as if it were solid.

In these Clipping pictures blue marks what came through without cloth straight behind it. Look at them before you act.

The numbers find the faults of one build. Don't call one build better than another by them: on one gown a similar count said seven
times better, and six blind critics saw no gain. Take the same frames of both with `--before old.pmp --rate 60 --moments "Run 3" "Run 8"`,
the worst of each and some spread evenly over the stride, and judge the pictures without knowing which is which.
`--through` itself takes no `--before`. With `--frames 100 160` it reads that part of the movement.

### Clipping: skin through the cloth

Coloured spots show where skin lies outside the cloth in front of it, from 0.05 to 20 mm
deep. Always ask for `Real` as well and look at the same spot there: transparent cloth, folds
and cutouts can fool the measurement.

Under each picture's name the run prints where on the body it happens, how many pixels, how
deep and through which piece, for example `right hand 82 px 19.93 mm through top.2.1`.
A hand that rests on a skirt goes through it because of the pose, and no change to the skirt
can fix that. When a hand is in the list, read the last entry: it says what is left without
hands, or `nothing but hands`.

The `.json` beside each Clipping picture lists every spot under `Spots`, and the deepest pixel of
each body part under `Regions`, with depth and piece. Their `X` and `Y` are what `--source` takes.

Read the separate tail line even when skin has no overlap. Cyan shows where the visible tail passes
through worn clothing within 20 mm. A few pixels can be fur touching the edge of an opening.
Green means hair lies in or on clothing and can be quite right. Both skip stock underwear.
`Tail` and `Hair` in the JSON have their own `Seen`, `Pixels` and deepest pixel per piece.
`Seen` of zero means nothing was checked there. `tail not measured: parts are missing`, or
`some clothing has no name`, means that nothing is known about it, and `Pixels` is `null`.
`tail not fully measured` stands beside a count that can be too low. The picture names the two
largest meshes, the console and the JSON all. Neither changes the skin numbers.
A `tail ornament` such as a bow is neither tail nor clothing. An Au Ra's tail counts as skin and
as tail, with the same pixels. `Underwear`
breaks out contacts already included in the skin total. With `--hide-tail`, check the reminder
in `notes.txt` and take another view with the tail before judging the back.

`Not measured: shoes (sho) not in this picture` means that nothing was checked: choose another view.
`hidden in this picture` says that something is in front, and `with only 1% of the shoes (sho) in it` that
next to nothing was checked. In the JSON files `Pixels` is `null` when nothing was measured. In
`timeline.json`, `Unseen` is `true` for a picture without the clothes, or with hardly any of them, also where
`Pixels` is 0: don't count it as clean. In the `.json` of a picture, `Unseen` lists the slots that nobody sees.
Cloth and Backs differ in both: see below.

No colour in one view means only that. Check the poses that stretch the piece: sitting for
skirts and hips, `Sprint 4` and `Sprint 14` for legs, `Arms up` for tops.

### Gaps between pieces

Use `--materials Real Gaps` for skin showing between edges such as a cuff and sleeve.
Check the pink patches inside white rings in Real. Orange is the part where one looks inside,
because the skin turns its hidden back to the camera there. A picture without the clothes says
`Not measured` and has `Pixels` set to `null`. The same recording can still show the seam
from another side.

- Each moment also gets 36 views around the body, level and 20° above. Read `AllRound` in the
  picture's JSON for the largest projected area, its direction in degrees as in `--views`,
  and how many sides showed it. One requested view per moment is enough for that scan.
  To inspect a place in Real, replace `--views` with its `CameraArguments` from
  `AllRound.Places`. Keep the same outfit and moment.
- `gaps.json` groups places within 30 mm on the resting skin and names the moment with the largest opening.
  Add `--before previous.pmp` to see which are new, gone or in both, by moment and overall.
  An opening beside one that both builds have gets a line of its own. `Not compared` gives its
  reason. A `Glimpse` showed from one side only and can depend on a degree. The `--camera` line
  under a place gives a close-up of it.
- A patch must be at least 1 mm², with cloth all round it. Worn cloth must have covered
  more than half of it within 15 mm at rest. Inspect `BareAtRest` for other openings.
  `Also open at rest` under `From all round` names the largest of each part of the body, bare
  hands included. `Open at rest too, only in the new build` can be a sleeve that became too short.
- `OpenWork` lists meshes bordering more than ten openings in one view. Check nets, lacing
  and the seams against them by eye. The list at the end skips those edges in every moment,
  a picture only in its own. `Not compared: edges at …` names nets that both builds have.
  Read each `Warning:`. A mesh that is open work in one build only can have a damaged seam.
  Gaps also misses texture cutouts, glass and holes over missing skin, and takes lace for solid. Try Backs
  for exposed linings.

### Cloth: one layer through another

`--materials Cloth` colours each pixel where a piece is seen that another one should cover, such as a bra strap in front of the
neckband. The resting model says which one belongs on top, so you name nothing and check the whole outfit at once.

- Each line is one mesh through another, with its pixels, the depth in mm, and the two pieces at the deepest pixel.
  Crossings through other cloth come first, with white rings. Pale marks show crossings within one cloth.
- Cloth and Backs give up to three body locations per line. The JSON lists all of them under `Where`. In Cloth these
  refer to the visible piece. See `OuterWhere` for the one it comes through. In Backs a hole is located on the omitted surface.
- Pieces of one mesh count as one cloth. To group several meshes, use `--one-cloth cotton+lace+trim top.5+top.6`.
  Each word groups the short material names or mesh IDs in it, separately in each equipment slot. Take the names from
  `--list-meshes`. A large number within one cloth can still be a fault.
- Prefer material names with `--before` and `--every-option` because mesh numbers can shift. A match in either version is enough.
  Each combination that lacks a name gets a note. If a list includes `--regression`, put `--one-cloth` on individual
  Cloth lines. Regression rejects the option even when it comes before `--jobs`.
- With `--before`, Cloth compares by material and body location. `band (top) isn't there or can't be checked after` means that this
  mesh is see-through, hidden or gone in the new version, so nobody knows whether the crossing is repaired. The console shows changes above 20 pixels and above
  a quarter of the larger number. Across a frame range it shows up to eight changes through other cloth and three
  within one cloth. See `cloth.json` for all rows and `NotCompared` for any reason a comparison was skipped.
- A fold and a crossing through other cloth can share a pixel. Both totals include it and `Pixels` counts it once.
  If the engine leaves parts out, `OtherCloth` is `null` even when folds are visible.
- `loose pixels not counted` are dots and lines one pixel thin along seams. Come closer to check stitches and thin cords.
- `top.2, doubled piece 1` is cloth of the mesh `top.2` that has each triangle twice, as a front and a back in the same place. It
  has no ID of its own: `--hide top.2` hides the whole mesh, and `--layers` can't measure it.
- A piece that is on the wrong side at rest too isn't found, nor is a fold through its own piece. Look at Idle yourself.
- Only pieces that lie over each other at rest, within 30 mm, are compared, and only down to 20 mm deep. A cuff or a glove that goes
  through a skirt isn't found, nor what is behind see-through cloth. Look at those in `Real`.
- Where you look at the inside of open cloth, as into a skirt from below, layers can be missed. Look at the same place from outside.
- `are made for different people, so not compared`: those two models have no common resting pose. Look at that seam yourself.
- It finds what sticks out in the picture. Take the views and poses that stretch the place, "Run left 3" for example.
- The `.json` of the picture has each pair of pieces under `Crossings`, in `Pairs`, with `X` and `Y` of the deepest pixel. For Cloth
  and Backs, `NotInPicture` and `SeeThroughOrHidden` list the slots that weren't checked, and in `timeline.json` `Unseen` is `true`
  only when none of the clothes is seen: look at the picture where just an edge of them is in it.

### Backs: inside out

`--materials Backs` marks in pink where the back of a surface is seen, in orange where the nearest surface turns its back and is
left out, so that one sees through it, and in blue where the normals and the order of the corners disagree, so that light falls on
it from the wrong side. Black cloth hides these faults from the eye. Check every new package once like this at Idle, from the front
and from the back.

`81% of it` is a share of what this picture shows of the piece, so what decides is where the colour lies:

- On the outside of a piece: it is inside out. Pink or orange: turn its triangles round, and its normals with them if they point
  inwards too. Blue: turn only the one of the two that is wrong. A lining is the exception: it faces in, so where it comes through
  its cloth it is pink on the outside, up to 100 %. If `Cloth` marks the same place, correct that and turn nothing.
- Where one looks into an open skirt, sleeve or collar, or at the back of a scarf: pink is right there, up to 100 %. Sitting shows
  the inside of a skirt, for example. **Don't turn anything** before you have seen the outside of the piece marked in another view.
- Orange there is a hole: give the cloth a lining, or let its material show both sides.

`has a front and a back in the same place and shows both, so it may flicker`: let that material hide backs.
The `.json` of the picture has each marked piece under `Backs`, in `Pieces`, with its share and one of its pixels.

### Identify any pixel

```powershell
& $af "out\detail" "my-outfit.pmp" --moments "On a chair" --views "back hips" --materials Real Parts --what 490 490 480 545
```

Give `--what` one or more X Y pairs from the full-size picture. Start at 0, 0 in the upper left.
Each picture gets a `.what.json` for the same frame, with any material. Read `Surfaces` front to
back. `DistanceMm` is depth along the camera axis and `BehindMm` is how far behind the first surface.
`Culled` marks sides the renderer skips, such as the back of a leg. The first side with
`Culled: false` is the closest one drawn. Sometimes all sides are hidden.
Check the name as well as the shader kind. The game's own shorts can be a Garment. Irises have depth
but no posed position. An empty list means background. Check hidden pieces and option choices.
The recording misses transparent passes, including some hair, and sees through scenery. A material
marked `AlphaTest` in the JSON can have a hole at the pixel. Verify in Real.

Parts assigns one colour per outfit mesh and distinguishes skin, face, hair, tail, ears, shorts
and other underwear. It paints the full cards for hair, tail and lashes, including texture holes.
The picture names the visible character groups and largest meshes by ID and material. The JSON
`Legend` lists them all with pixel counts and base colours before shading.
A mesh keeps its colour for the whole run, with other options and with `--before`. Between runs a
few colours can change, so go by the key and not by the colour.
If the key covers a part of the character, look at `X, Parts.plain.png` beside `X, Parts.png`: the same picture without
the key. `Key` in the JSON has `CoveredPixels` and the parts it hides by more than half, `MostlyHidden`.
Each saved `.fit` has a `.parts.json` identifying its draws in order. With Clipping and Clearance
the geometry is still AFI3. Use the names in the sidecar even when two draws have the same size.

### Source: from a pixel to the mesh

`--source peak` follows the deepest spot of each Clipping picture, or the widest gap of each
Clearance picture, back to the model. The deepest spot may be a hand. For another body part, give the
pixel from the `.json` instead. `--source 744 1130` does so for one pixel, counted from the
top left of the full-size picture. The `.contact.json` beside the picture names for both surfaces the piece, material,
mesh, triangle and vertices, with their positions at rest and their bone weights.

- `Contact` is null when nothing was measured at that pixel.
- `Source` is null when the triangle can't be told apart from others. Don't guess it then.
- Mesh, triangle and vertex numbers start at 0, as in the model. The numbers in IDs start at 1:
  `top.3.2` is the second piece of `Mesh` 2. Weights are shares of 255. Rest positions are in
  millimetres on the axes of the model.
- `NormalDistanceMm` of `Target` equals the depth when the two surfaces are parallel, and is
  smaller the more they are tilted to each other. Neither number is the amount to move the cloth
  by. Find the cause first: the pattern, the weights, or a missing cut in the skin.

Use `--source all-spots` with Clipping to get the deepest pixel of every separate overlap,
including single pixels. Read each `Spots[k].Contact` alongside `Spots[k].Spot`. The top-level
`Contact` is still the overall peak. Null `Pixels` means unmeasured. Read `Unknown`, `LeftOut`
and `Unseen`. Run Clearance separately.

### Openings: collars, armholes and hems

```powershell
& $af "out\collar" "my-outfit.pmp" --openings top.1.1 --moments Idle --views "front Shoulders" --materials Real Clipping
```

Take the ID of a piece of the outer cloth from `--list-meshes`. The run measures from each open edge that
closes to a ring to the nearest skin of the body and face, all the way round, also where the camera can't
see it. It prints every ring, and the `.openings.json` beside the Clipping or Clearance picture has every point.

- One run measures one piece, together with all pieces of the same mesh (`Group` in `meshes.json`, such as `top.1`).
  A trim of another material is another mesh and has edges of its own. So measure the trim of a collar as well as
  its cloth, each in a line of its own with `--jobs`.
- Find your opening by its height, `Y` of `RestCentreMm`, and its length, `RestLengthMm`. `--openings top.1.1 0`
  measures only the first ring of the list.
- `ClosestMm` is the distance at the closest place. Below 0, the edge is inside the skin there. `InsideMm` is how much
  of its length is more than 0.05 mm inside, and `Inside` marks those points in `Samples`. Go by these three.
- Where skin presses into skin, as at the hips when sitting or sprinting or under a lowered arm, only a part of what is
  inside is counted. `InsideMm` is the least it can be there, so look at the Clipping picture as well.
- The size of `SignedMm` is always the distance to the skin, but its sign can be wrong: below 0 beside skin that was cut
  away under the cloth or beside a fingertip, above 0 in a fold. `Inward`, `MinimumMm`, `MedianMm` and `MaximumMm` go by
  that sign too. The closest place is the sample whose `SignedMm` has the size of `ClosestMm`.
- `Unmeasured` counts points without skin within 100 mm, as on a wide skirt. Their `SignedMm` is `null`, and `MaximumMm`
  leaves them out.
- A large distance isn't always a gap. Where the skin was cut away under the cloth, the nearest skin is what is left
  beside it. It can also be a hand or an arm close by. `Target` says where it is, and `RestMm` where the edge is.
- Read `Problems`, and check that `FaceTriangles` isn't 0 for a collar. An edge that branches isn't in the list, which
  says nothing about its fit. Cloth that has each triangle twice, as a front and a back in the same place, can't be measured.

The numbers are the same from every side, so one view for each pose is enough. With `--keep-fit`, a run also saves
each Clipping or Clearance picture as a `.fit` file, often of 40 MB. `& $af --openings-from pose.fit` lists the clothes
drawn in it by number, and `& $af --openings-from pose.fit new.json 12` measures number 12 without the engine. The
run says which number the piece had. To find another one, add up the `Triangles` of its mesh in `meshes.json`. The
numbers change from picture to picture.

### Regression: the same poses for two versions

```powershell
& $af "out\check" "new.pmp" --before "old.pmp" --regression --repeat 2
```

Measures Clipping in 33 combinations of sitting, running and sprinting frames and views, for
both packages, and ranks what got worse. Read `regression.json`, and look at the pictures that
it names. `regression.html` is the same report for the user.

- **New** and **Worse**: more skin shows in every repeat. **Cleared** and **Improved**: less.
- **Variable**: the repeats overlap. Look before you decide, or repeat more often.
- **Stable**: as much skin shows as before, so a fault is still there. **Clear**: none shows in
  either version.
- **Unseen**: none shows because the clothes aren't in the picture, or hardly. Give that case another view.
- Use at least `--repeat 2`. One capture can't show how much the cloth's own motion varies.

For checks of your own, give a file: `--regression suite.json`.

```json
{ "Cases": [
  { "Name": "Stride", "Motion": "Run", "First": 11, "Last": 15, "Views": ["front hips", "320 hips"] },
  { "Name": "High step", "Motion": "Idle", "First": 0, "Last": 0, "Pose": "Left knee up", "Views": ["55 hips"] }
] }
```

### Pieces, gaps and straps

`--list-meshes` writes `meshes.json` in a second, without the engine. It lists every piece with
its ID, such as `top.3.2` (slot, mesh and piece, counted from 1), its material, place and number of
triangles. IDs belong to one build of one package with one set of options, so list them again after
a change. With `--before` it writes one list for each version. If the IDs of the earlier one differ,
give them with `--before-layers` and `--before-hide`. For `--bend` and `--openings`, run each version by itself then.

`--layers top.5.8 top.5.15` measures the smallest gap between two pieces in each moment and
writes `layers.json`. Zero can mean an intended seam, a touch or a crossing: look at the
picture. If `MeasuredTriangles` is below `ModelTriangles`, part of the piece wasn't measured.

`--bend top.2.3` compares a strap or ribbon in the pose with the same strap at rest, prints by how
many degrees the pose bends it and where, and writes `bend.json`. A few degrees are fine. From about 10 on, look
for a kink. The same place in every pose points to the bone weights there. The two ends have a
number of their own, because a strap hinges where it is attached. This works for a narrow band
with two ends, not for a loop.

### Clearance and Sections

`--materials Clearance` colours the cloth by its distance to the skin below, in mm: blue 0,
turquoise 2, green 5, yellow 10, orange 25, pink 100. Hatching wasn't measured, often because the
skin under it was cut away. `--materials Sections` colours the skin by body part.

### Shiny materials

A shiny surface shows what is around it, and the quiet Studio gives it little to show. Check it
in `--place Stripes` and outdoors, in `Real` first. `Mirror` makes small dents easier to see.
`--sweep 24` turns the light once around the character in 24 steps and writes `stripes.html`, which plays
them. `--light-steps -6 -3 0 3 6` holds the angles you name in any place and writes
`light-steps.html`.

### Other bodies and faces

`--bodies Seeker Rava "Au Ra"` or `all` tries a full outfit on female samples of other clans.
`--bodies Roegadyn Hrothgar` tries both clans of each race. For individual samples use
`--bodies "Sea Wolves" Hellsguard Helions "The Lost"`. These four are temporary body samples
only. They use the game body or the installed Bibo+ Medium, like **Body** under **Check fit**.
`--faces Midlander-m-7 Keeper-f` or `all` tries head gear, on both sexes. `all` takes a while.
A package without a model for a clan can show the game's own gear there.

## Several checks in one run

Starting the engine takes about 30 seconds, longer than most pictures. Write one check per
line, a folder name first, and start them together:

```
# checks.txt
--camera "left cuff" 20 4 560 60 700 0 --lens 14
details   --moments Idle --views "@left cuff" front --first
standing  --moments Idle --views front 45 left back
moving    --moments "On a chair" "On the ground" "Run 5" "Sprint 14" --views "front hips" "320 hips" "back hips" --materials Real Clipping
straps    --haircut 1 --moments Idle "Sprint 4" --views "front Shoulders" "45 Shoulders" "back Shoulders"
outdoors  --place Savanna --light 90 --moments Idle "Run 5" --views front 45 back
dyed      --dyes "Snow White" --moments Idle --views front back
```

```powershell
& $af "out\build-3" "my-outfit.pmp" --options "Fit=Tight" --jobs "checks.txt"
```

What stands before `--jobs` applies to every line, unless the line gives it again. All lines are
checked before the engine starts. Mistakes are reported together and stop the list. If one job
fails during capture, the others still run and the exit code is 1.

A line beginning with `--camera` defines a view for the whole file, even for earlier lines.
Use a unique, nonnumeric name and the usual camera values. The only option on that line is
`--lens`. If present it wins over the job's lens. `--views "@left cuff"` gives
`Idle, Camera left cuff.png` and `Camera left cuff.json`. Names ignore case. A regression
suite looks in its own cameras first, then the job file, then the studio.

Add `--check` to the command to count pictures and starts and find bad lines without taking a turn
or writing any files. It also checks a single run. Only the engine can tell whether a pose bone
exists and what the camera sees.

Add `--keep-going` to run the good lines. A bad moment or option combination skips the whole line.
Read `notes.txt` for each one skipped. The exit code is 1 if any were skipped. With both
`--check --keep-going` the exit code is 0 if any good line remains. Both flags go on the command
line, outside the file.

Read the plan for the order, picture sizes and estimated time. Mark the lines you need soonest
with `--first` in the file. This includes all their `--every-option` runs. The marked lines share
starts by size, then the others begin with the size already in use. A single mark costs no extra
start. Each job reports how many are done and about how much capture time is left, excluding
the wait for a turn.

## Reading the results of a run

Open `jobs.json` in the folder of your command first. Look up the relative folder under `Jobs`,
with backslashes and ignoring case. A command without `--jobs` or `--every-option` has the
entry `.` there, and a line with `--list-meshes` has none. Check the command, list
checksum and start time. Other commands can have entries here too. New job folders appear only
as their jobs begin.

Use a set only if its entry says `finished` or `kept`, `State` in its `run.json` is `finished`,
`Started` there is later than the start of your command, and `Packages` there has the `SHA256` of
the package you gave. For a package that is a folder `SHA256` is `null`, so compare `Path` and
`Name` there. A command that writes straight into the folder of one job keeps its own
`jobs.json` there and doesn't touch the common one, so only `Packages` shows that the pictures
are now those of another build.

| State | What to use |
|---|---|
| `waiting` | Leave this folder alone. It can hold the previous set. |
| `skipped` | Read the error. This command took no pictures for the line, or the packages no longer have this combination. |
| `working` | A locked `.in-use` means the run is active. Without it, the run stopped. Use only complete entries in this run's `Pictures`. |
| `finished` | Read the complete set from the job's `run.json`. |
| `kept` | A verified finished set. `Taken` in `run.json` says when and where the pictures were taken and with which packages. If copied from another folder, `KeptFrom` names it. |
| `failed` | Read `Error`. Check the start time before trusting any partial results. A failed move leaves the old record intact. |

Waiting and working count only while `Process.Id` is alive with the same `Process.Started`.
Retry a read if Windows briefly refuses it during replacement. A folder without `run.json`
has no current inventory. A mesh listing never creates one.

Use each `Pictures` entry's `File`, `Also`, actual motion and frame, and camera `Line`.
Read `Files` for sheets and reports and `Said` and `Notes` for measurements and warnings.
If a warning says that a package names a texture it doesn't hold, correct the package. The
pictures are taken without that texture and can still look almost right. A missing model or
material stops the line.
A stopped run can leave a partial PNG outside the record. Don't infer results from filenames.
The next run into a folder moves the set that is there under a common `earlier YYYYMMDD-HHMMSS` folder,
preserving job paths. Skip these folders when walking results. Pass one directly to `--compare-with` to
compare against that set. An old comparison page can link to newer files. The earlier sets stay until
somebody deletes them, so ask the user when they take much space. Files that aren't from a run stay
where they are. After a run that was stopped, PNG and `.fit` files
newer than its start count as part of it. In a folder from AetherFrame 1.6 or earlier, all of them do.

`run.json`, `jobs.json`, `notes.txt`, `engine.log`, `comparison.json` and the HTML pages name folders of this PC, which can
have the user's name in them, the graphics card and the character. To show results to others, pass on the PNG files alone.

To continue after a stop, repeat the whole command with `--go-on`, also what stood before `--jobs`, such as
`--options`. Another choice makes other pictures, and none would be kept. For a new build, give it one or
more earlier roots. Put the packages before `--go-on`. With `--jobs`, give the common folder. Use `--only` with the names of the job lines you need. Preview first if useful.

```powershell
& $af "out\build-4" "my-outfit.pmp" --options "Fit=Tight" --jobs "checks.txt" --only details moving --go-on "out\build-3" --check
```

Remove `--check` to take the remaining pictures. The command checks here first, then each
earlier folder. It compares the effective `Inputs` by fingerprint and checks the length and
SHA-256 of every output, including masks and sheets. Unused changes in a package can leave
the pictures reusable. A damaged file means the whole job runs again. Regression always runs.
Kept jobs repeat their measurements and notes and count in `--compare-with`. Taking pictures
with that option requires masks, so an earlier unmasked set will be taken again.

## A way of working

1. Build the package and run the checks above on it.
2. Look at the sheets. Open the full-size picture of anything odd, and find the piece with
   `--materials Real Parts` from the same view.
3. Find what causes it, such as the pattern, the weights, a normal map or a dye row, and correct
   that. Don't hide it from the camera.
4. Compare with `--before`, then run `--regression`. A fix in one pose often moves the fault to
   another.
5. Show the user the pictures, with what is still open.

The game's physics move hair and skirts, and the wind moves leaves. Compare versions in the
Studio, and repeat before you believe a small difference. In pictures of the Winter Garden and the Eclipse from
AetherFrame 1.8 or earlier, small buttons, cords and trims can lack their shadow, and outfits of more than 128 meshes can lack
other shadows and reflections. From 1.7, so can very detailed outfits. With `--hair` other than `Game`, the hair can differ too, in every place.
Take those of an old build again before you compare them.

Outfits have authors. Keep pictures and `--keep-fit` files of somebody's mod private unless the
user says otherwise. The pictures also show Square Enix's work, without the benchmark's logo and
copyright line, so whoever shares them should credit Square Enix.

## When something goes wrong

| Message | What to do |
|---|---|
| The game engine stopped | The PC may have too little memory: each engine takes about 5 GB. In the Winter Garden, under the Eclipse, in the Sun Court, in Neon Rain, at the Lake and most of all in the Golden Gallery, a lower `--render-scale` needs less graphics memory. If another run is working, wait until it ends, then try once more. If it stops again, tell the user what you ran, with the log that the message names. |
| "not all of the character fits in the rays" in `engine.log` | The outfit has more triangles or meshes than ray-traced light can take, so some of its shadows and reflections are missing. Leave out what isn't needed, or tell the user. |
| Another picture run is working in ... | Give this run another folder. |
| There is not enough space on the disk | Packages are unpacked in the TEMP folder of Windows, usually on `C:`, until the command ends. A long list of large packages can need 20 GB there. Make room on that drive, or split the list with `--only`. |
| The game engine hasn't answered for two minutes, or five | The PC may be busy with the game, the studio or another run. Try again when less is open. |
| Open AetherFrame.exe and select your installed ... folder | If `Setup.cmd` never ran, the user runs it. If the game was moved since, the user opens `AetherFrame.exe`, which asks for the folder. |
| Only head gear is shown | Add `--full-body`. See **Character** above. |
| Warning: ... can't be shown without Bibo+ | The outfit was made for the Bibo+ body, which this copy doesn't have, so its clothes are missing in the pictures. Tell the user, and don't judge the fit from them. The user closes AetherFrame, runs `Setup.cmd` again and chooses their Bibo+ package. |
| Warning: ... the Bibo+ that is installed has no skin for this clan | Skip this clan's fit results. The user closes AetherFrame and runs `Setup.cmd -BodyPackage "<their Bibo+ package>.pmp"` with a base package that includes the missing skin. Older installations can lack the female Hrothgar skin. |
| Warning: ... without the skin of another body | The outfit was made for a body that `Setup.cmd` can't add. It shows only if its package brings that skin along. |
| Warning: ... a file of the skin isn't here | The package brings a skin that uses this file, but not the file. Whoever makes the outfit has to add it. |
| A clan, `before` or `after` in front of such a warning | It is only about those pictures. The others are complete. |
| "Not measured: parts are missing", or "parts are missing" beside a measurement | One of these warnings is at the start of the run. `LeftOut` in the `.json` file names the missing pieces. |
| "Not measured: ... not in this picture" or "Not measured: ... hidden in this picture" | Nothing was checked, so this says nothing about the fit. The camera doesn't see those clothes: choose another view. |
| "not in this picture" or "hidden in this picture" beside a measurement | Those clothes weren't checked in this picture: choose another view for them. The others were, and overlap that is listed is real. A piece that is all under the skin is hidden too. |
| "..." isn't one of: ... | Take a name from that list. |
| ... has no times of day for --time | Only the Lake and the Golden Gallery have them. Add `--place Lake` or `--showcase "Golden Gallery"`, for example, or leave out `--time`. |
| A place such as Winter Garden, Eclipse, Sun Court, Neon Rain, Lake, Golden Gallery or Salon isn't in the list | Its files are missing. `pictures.cmd --version` says how to bring them back. |
| 2 other picture runs are working | Wait. This run starts when it is its turn. Others may be waiting too. |

When the user reports a problem, include the exact command and what the engine said last. That
is in `engine.log` beside the pictures (with `--jobs`, in the folder of the job that started the
engine), and in `benchmark\aetherframe.log` for the studio.

## Updates

`pictures.cmd --version` prints this version and whether there is a newer one. After the user
agreed, and with the studio closed, `pictures.cmd --update` installs it. Outfits, saved looks and
settings stay. An update that brings a new place downloads 100 MB or more, 390 MB for the Lake and 440 MB for the Golden Gallery.
It says how much as it starts. On a slow connection it can take 15 minutes or more, so let it run in the background: a download that is stopped begins again from the start. If the user doesn't want it, `pictures.cmd --update skip` keeps later runs from asking
until the version after.

## What the user can do in the window

Tell them about these when it helps. Some have no counterpart in `pictures.cmd`.

- Drop a `.pmp` onto the window. When it is built again in place, it reloads by itself, so they
  can watch your changes.
- **Outfits, Saved looks** keeps the character with clothes, dyes and options, by name. Use it
  with `--design`.
- **Outfits, Game gear** puts on any piece of the game's own gear, alone or under an outfit.
- **Character** has the skin, hair, poses and wetness. **Haircut, face, body...** changes the character.
- **Scene** has the place, the weather, the time of day and the light. At the Lake and in the Golden Gallery, **Time of day** has the
  five times of `--time`. Changing it keeps the view and where the character stands. In the places for pictures, **Behind the character**
  chooses what `--light` does here: in the Golden Gallery **Gallery** (0), **Windows** (80), **Doors** (180) or **Mirrors** (250). The bar
  below the picture plays animations, also in slow motion or frame by frame. The keyboard moves the character.
- **Check fit** looks for skin that shows through in five poses from four sides, and brings the
  user to the worst spots. **Look closer** has most measurements above, to point at with
  the mouse, and compares two packages: **This picture only** is Clipping with tail and hair, **Gap between two pieces** is
  `--layers`, and **Gaps between pieces** is Gaps. Only `pictures.cmd` has `--through`, `--rate`, `--bend`, `--bones`, `--what`, `--one-cloth`, Parts with its
  key, the comparison of saved pictures and lists of jobs. **Around an opening** marks each collar, armhole or hem on the picture. **Through
  a whole motion** is Clipping along the animation that plays, up to 20 mm deep and from the view on screen, so it isn't `--through`. **This
  picture only** has **Save every spot…**, which is `--source all-spots`.
- **My views** has **Left foot** and **Right foot**, which stay on that foot in every pose, and **Long lens**, which
  shows as much from further away. **Wide** has more of the place, and **Low** looks from near the ground. Those two keep
  their own lens. **Keep this view** saves a view by name, with its foot and its lens. Use it with `--views "@Name"`.
- **Check fit, Hide parts** hides parts of the clothes and of the skin. **Hide left side** and **Hide right side** leave
  one shoe of a pair.
- **Save picture** saves what the picture shows, up to three times larger, in the user's Pictures folder.
  In the Winter Garden, under the Eclipse, in the Sun Court, in Neon Rain, at the Lake and in the Golden Gallery the largest size depends on the memory
  of the graphics card.
- **Ctrl+Z** undoes what the user changed in the window, up to 100 steps back, and **Ctrl+Y** redoes it.

## In a project of your own

A project that builds outfits can carry this in its own instructions for agents:

```
Look at every new package in the game engine before showing it to the user:
  & "C:\path\to\AetherFrame\pictures.cmd" <new folder> <package.pmp> --before <previous.pmp>
Open the sheets it prints, and fix what you see. The guide is AGENTS.md in AetherFrame's folder.
```
