# Tether session protocol

The operator script for one session, and the exact text participants see and hear in VR.
Setup, data handling and troubleshooting are in [collection_manual.md](collection_manual.md).

Words in **bold quotes** are said to the participant as written. Keep them the same for everyone:
differences in what is said can change behaviour. Answer questions briefly and neutrally ("Just do
what feels natural"); never suggest how fast or how well to do a task.

## 1. Before the participant arrives

- Headset charged, lenses clean, boundary drawn, monitor running and paired (manual §2).
- Session set up in the dashboard with the participant's pseudonymous ID; consent already
  recorded on paper (kept separately from the data).

## 2. Introduction and fitting (≈ 5 min, headset off)

**"Thank you for coming. Today you'll wear a VR headset and do three short activities on a
floating island: sorting objects, walking to markers and building a small tower, some with the
help of a little robot called Pip. You'll do them with the controllers and with your bare hands.
It takes about 45 to 55 minutes, with breaks."**

**"The headset records how your head and hands move and where you are looking. It does not record
video, sound or anything about your surroundings. Your data is stored under a code, not your name."**

**"You can stop at any time without giving a reason. If you feel dizzy, sick or uncomfortable,
just say 'stop' and I will help you take the headset off."**

**"You will stay inside a two-by-two-metre area. If you come close to the edge, a grid appears in
the headset. I am right here the whole time."**

Fit the headset: adjust the back strap and top strap, check the image is sharp (move the
headset up or down slightly), adjust the lens spacing. Glasses: use the glasses spacer.
Hand over the controllers with the wrist straps on. Stand the participant in the centre, facing
the agreed wall, and recentre.

**"Everything else is explained inside the headset. Please don't talk during the activities
unless you need something. Are you ready?"** → press **Start session**.

## 3. In VR (operator watches the dashboard)

The participant reads and hears every instruction in the headset; the operator says nothing
except what is listed here.

| Moment | Operator |
|---|---|
| Participant asks what to do | **"Please read the panel in front of you. You can press 'Hear again' to listen."** |
| Participant stops moving for > 20 s mid-task | **"Please carry on with the task on the panel."** |
| *Put the controllers down* step | Take the controllers from the participant and put them on a real surface outside the boundary. **"I'll take the controllers for now."** |
| *Pick up the controllers* step | Hand them back, straps on. |
| *Pip will finish the tower* block | Nothing. The participant stays still while Pip works; this is intended. |
| Break | **"Take a rest. You can keep the headset on or I can help you take it off."** If taken off: refit and recentre before *Continue*. |
| Participant near the boundary edge | **"Please step back towards the middle."** |
| Any interruption | **Pause**, deal with it, **Resume**. Note it with **Mark bad** if it affected a trial. |
| Participant wants to stop | **"Of course."** **End session**, help them take the headset off. |

## 4. What the participant sees and hears

Text on the panels (also read aloud by the headset's text-to-speech voice). Button labels in
*italics*.

**Waiting room**

> Please wait. The researcher will start the session.

**Welcome** (first session) — *I'm ready*

> Welcome! In this session you'll do three short activities on a floating island. We record how your head and hands move and where you look — nothing else. You can stop at any time: just say so to the researcher. Press the trigger on 'I'm ready' to begin.

**Welcome back** (follow-up sessions with short instructions) — *I'm ready*

> Welcome back! Same as last time: three short activities on the floating island. We record how your head and hands move and where you look — nothing else. You can stop at any time: just say so to the researcher. Press the trigger on 'I'm ready' to begin.

**Start of each immersion condition** — *Continue*

> Take a moment to look around the island. Press 'Continue' when you're ready.

**Changing input**

> Put both controllers down on the table and hold up your hands.

> Pick up both controllers.

**Practice** (the first time each input mode is used)

Controllers:

> Grab: squeeze the side (grip) button. Point and select: aim and pull the trigger. Move: walk.
>
> Practice: put the ball in the basket, then walk to the glowing marker.

Hands:

> Grab: pinch or close your hand around an object. Press buttons: touch them with your finger. Move: walk.
>
> Practice: put the ball in the basket, then walk to the glowing marker.

**Activities** (each preceded by its panel) — *Start*

| Activity | Panel text |
|---|---|
| Sorting (12 objects, max 3 min) | Pick up each object and place it in the basket of the same colour. |
| Markers (8 markers, max 2 min) | Walk to each glowing marker. A new one appears when you reach it. |
| Tower alone (6 pieces, max 90 s) | Build the tower on your own. Pip will watch. |
| Tower with Pip | Build the tower together with Pip. Press A (or touch the 'Ask Pip' button) to ask Pip to place the next piece. |
| Pip finishes | Lower your controllers and stay still. Pip will finish the tower. |

In hand mode the participant asks Pip by touching the floating *Ask Pip* button (there is no A
button).

**Questionnaire** (after each condition)

> A few questions about the island you just visited. Point at a number and pull the trigger, or touch it with your finger.

Slater-Usoh-Steed presence questionnaire (6 items), adapted: 'the virtual environment' -> 'the island'. Check the wording against the version you cite before the study.

| Item | Question | 1 = | 7 = |
|---|---|---|---|
| sus1 | Please rate your sense of being on the island, where 7 represents your normal experience of being in a place. | Not at all | Very much |
| sus2 | To what extent were there times during the experience when the island was the reality for you? | At no time | Almost all the time |
| sus3 | When you think back to the experience, do you think of the island more as images that you saw or more as somewhere that you visited? | Images that I saw | Somewhere that I visited |
| sus4 | During the experience, which was the strongest on the whole: your sense of being on the island, or of being elsewhere? | Being elsewhere | Being on the island |
| sus5 | Consider your memory of being on the island. How similar is it to your memory of other places you have been today? | Not at all similar | Very similar |
| sus6 | During the experience, did you often think to yourself that you were actually on the island? | Not very often | Very often |

**Break** (after the first condition's questionnaire, at least 60 s) — *Continue*

> Time for a short break. Rest for at least a minute; 'Continue' unlocks when the break is over.

**End**

> All done — thank you! Please stay still while the researcher helps you take off the headset.

## 5. After the session

Help the participant take the headset off: controllers first, then loosen the back strap and lift
the headset forwards. **"Thank you. How are you feeling?"** Offer water and a seat; ask them to
stay a few minutes if they feel any after-effects. Note anything unusual in the collection log.

Then Pull & verify (manual §4).

## 6. Session structure (what the app runs)

1. Waiting room → welcome (or recap).
2. Condition 1 (high or low, by *Immersion order*):
   - Input block 1 (controllers or hands, by *Input order*): input switch, practice, sorting,
     markers, tower ×3 (by *Collaboration order*).
   - Input block 2 (the other input): input switch, practice, sorting, markers, tower ×3.
   - Questionnaire, break.
3. Condition 2: the same with the other immersion level, without practice (each input mode is
   practised once per session); questionnaire.
4. End.

Counterbalancing for participant number n: immersion order HL if n is odd, else LH; input order
CH if ((n − 1) div 2) is even, else HC; collaboration order = permutation (n − 1) mod 6. The
dashboard fills these in.

**Note for the study team:** the panels and questionnaire say "the island" in both conditions
(kept identical on purpose, so the only difference is the world). In the low condition the world
is a grey room; decide whether that wording is acceptable before data collection.
