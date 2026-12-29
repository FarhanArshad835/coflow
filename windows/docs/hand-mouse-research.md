# Hand mouse: what we simulated, what a real hand showed, and what we learned

29 December 2026. Covers the camera hand mouse on Windows, for a hand held up in front of the camera.

## In short

- **Six minutes of real use found a fault that hundreds of millions of simulated movements had missed.** The hand hung over the bottom edge of the picture, the model guessed the hidden parts, and 8 of 32 clicks came from those guesses. It is fixed.
- **Simulation is good at three things:** finding which failures exist, finding their causes, and showing that a change makes something else worse. It cannot say how often something happens to a real person.
- **The most useful simulation was not the biggest.** Simulated people living an hour at the computer rejected two changes that every larger run had praised.
- **Everything measured on simulated hands is marked as such below.** Real data so far: two recordings of one person, 5.5 minutes with a hand in view, 43 clicks.

## Where it stands

| | Simulated hour at the computer (600 hours) |
|---|---|
| Meant clicks that work | 91.0% |
| Clicks nobody meant | 2.8 an hour (half of the people below 2, one in ten above 9) |
| Menus nobody meant | 0.0 an hour |
| Scrolls nobody meant | 0.4 an hour |

Of the 2.8 wrong clicks, scratching causes 1.1, pointing 1.0, a phone in the hand 0.3 and a resting hand 0.3. How often people scratch or pick up a phone is an estimate.

## How a pinch is measured

The model finds 21 points of the hand in every picture. All distances are in *hand sizes*: from the wrist to the middle knuckle, about 9 cm on an adult. A click needs thumb and index finger to come within a limit of each other while the other fingers stay open. The limits are in [HandTuning.cs](../src/Coflow.Core/HandTuning.cs), the decisions in [HandPointer.cs](../src/Coflow.Core/HandPointer.cs).

- A normal pinch counts from about 1 cm between the skin of the two fingertips.
- A quick, loose pinch counts from about 2 cm if the hand is still and opens again.
- After 5 clicks it learns how closely its owner's fingers touch.

## What was run

The simulator is in [tools/handsim](../tools/handsim). It has a 3D arm with bones, joint limits and camera noise. The app's own `HandPointer` makes every decision, so nothing is a copy of the rules.

| Run | Size | Question |
|---|---|---|
| Map of failures | 42 million actions, 1.06 million simulated people, 4.85 billion pictures | What goes wrong, and why? |
| One, two and three joints together | every degree; the three-joint run was stopped after 14 of 20 parts | Which joints cause wrong clicks? |
| All 21 joints at once | 268 million Sobol points | Which postures click by mistake? |
| Every gesture from every posture | 2.1 million postures, 3.5 million actions | Where do gestures fail? |
| An hour at the computer | 200 to 600 hours for each version of the rules | What would a person notice? |
| Tuning | 9.9 million actions, 25 minutes | Are there better limits? |
| Small neural network | 3 of 6 examined when this was written, 8 to 11 billion pictures seen by each, many of them repeatedly | Can it refuse wrong clicks? |
| Real recordings | 2 recordings, 43 clicks | What did all of this miss? |

## Findings

### 1. What goes wrong most (simulated)

85.2% of 42 million actions came out right, with 107 different ways to fail. These numbers are from the rules at the start of the day.

| Action | Most common failure | Share of that action |
|---|---|---|
| Very quick tap | nothing happened: the pinch looked too weak | 23.0% |
| Double click | only one click arrived | 20.3% |
| Scroll with two fingers | it did not scroll | 9.2% |
| Double click | two clicks, not on the same spot | 6.8% |
| Click on a button | nothing happened: the pinch looked too weak | 2.1% |

A run of a billion actions was started and stopped at 217 million: the share that came out right and the number of kinds of failure had not moved. More of the same teaches nothing new.

### 2. Trying every joint at every degree is impossible, but it is not needed

The model has 21 joint movements. With about 60 to 140 degrees each, all combinations at every degree are far beyond any computer. A Sobol sequence spreads points evenly over all 21 at once. Impossible poses (fingers through each other) are left out, thin areas get more points, and coverage is **measured**. Coflow takes eight measures of a hand. How many fresh poses have an already tried one that agrees in all eight, within a tolerance?

| Points | tolerance 0.1 | tolerance 0.15 | tolerance 0.2 |
|---|---|---|---|
| 67 million | 62.7% | 86.0% | 94.8% |
| 134 million | 69.1% | 90.0% | 96.7% |
| 268 million | 74.9% | 93.2% | 98.0% |
| 268 million, thin areas refined | 75.8% | 94.4% | 98.6% |

The share of wrong clicks was already stable after 2 million points. Coverage kept growing, the answer did not.

![Twenty of the poses that were tried](hand-positions.png)

*Twenty of the 268 million poses, with the rules of that run. Thumb and index finger are coloured.*

### 3. Wrong clicks come from near misses (simulated)

Thumb and index finger approach each other and stop without touching. Share that clicked anyway, with today's rules and 16.8 million points:

| Closest gap between the skin | Clicked by mistake |
|---|---|
| 1 to 2 cm | 20.3% |
| 2 to 3 cm | 11.4% |
| 3 to 4 cm | 7.3% |
| 4 to 5 cm | 4.1% |
| 5 to 6 cm | 1.3% |
| over 6 cm | none |

Overall 7.2%. These are all possible postures, most of which nobody takes at a desk. Above 2 cm the usual cause is perspective: a finger that points at the camera looks as if it touched. In the run with three joints the index knuckle was involved in 69% of the wrong clicks.

### 4. Gestures work best with an upright, loosely open hand (simulated)

| Gesture, from any posture | Works |
|---|---|
| Scroll with two fingers | 96.9% |
| Fist to move the hand back | 96.5% |
| Move the pointer | 82.3% |
| Click | 73.6% |
| Right-click | 72.3% |
| Drag | 68.4% |
| Double click | 66.4% |

With the hand upright or leaning back and the other fingers loosely open it is 89 to 93%. Fingers that point at the camera are worst.

### 5. An hour at the computer decides (simulated)

People point, read, rest, talk, scratch, drink, hold a phone or a pen, type and leave. What counts is how often Coflow does something nobody meant.

| Version of the rules | Wrong clicks an hour | Kept? |
|---|---|---|
| Start of the day | 8.8 | |
| Looser limits for folded fingers | about 10 | no |
| A pinch also counts in a hand that leans forward | 13.7 | no |
| Today | 2.6 to 2.8 | yes |

The second and third version looked like clear wins before: the third raised working clicks from 77% to 90% over all postures. In daily life, a hand that scratches a head or holds a phone passes through those same postures. **Measure what a user would notice before believing any other number.**

### 6. Tuning found a trade, not an improvement (simulated)

25 minutes kept 10 changes. On people it had never seen:

| | Now | Tuned |
|---|---|---|
| Wrong clicks an hour | 2.6 | 2.2 |
| Double clicks that work | 71 to 77% | 74 to 79% |
| Hovering without a wrong click | 77 to 80% | 81 to 84% |
| Clicks that work | 89 to 94% | 89 to 93% |
| Very quick taps that work | 68 to 71% | 67 to 68% |

It was not taken over: it misses more taps, and only real recordings can say whether that is worth it.

### 7. A small network helps a little (simulated)

[HandSense.cs](../src/Coflow.Core/HandSense.cs) runs a network with 40 or 64 cells. It learns on the graphics card with [teach.py](../tools/handsim/teach.py), several are compared with [study.py](../tools/handsim/study.py), and it may only refuse a click, never add one.

| 200 hours, the same people | Meant clicks that work | Wrong clicks an hour |
|---|---|---|
| Rules alone | 89.4% | 2.7 |
| Rules and network | 89.4% | 2.3 |

Given more say, it refuses loose pinches that people really make: 3 to 9 of the 74 hand tests then fail. No network is shipped.

### 8. What a real hand showed

Coflow can now record the 21 points and its own decisions, off by default and never a picture ([HandRecord.cs](../src/Coflow.Core/HandRecord.cs)). A recording can be played through the rules again. That reproduced all 43 clicks at the same moments, so a change can be judged on real movements.

**First recording: 3.6 minutes with a hand, 32 clicks.** Eight clicks came within 5 seconds while the wrist was below the picture. How far the measured gap jumps between pictures:

| What the picture shows | Median jump, in hand sizes |
|---|---|
| Whole hand, well inside | 0.007 |
| Whole hand, near the edge | 0.016 |
| Base of the thumb cut off | 0.031 |
| Wrist up to 2% below the edge | 0.039 |
| Wrist 2 to 5% below the edge | 0.061 |

The gap went from 0.23 to 0.60 within one picture, which no hand can do. The old rule only looked at the two fingertips. Now no pinch counts while the wrist, the thumb or the index finger is outside the picture (`HandWatch.Cut`). Replayed, those 8 clicks are gone and the other 24 stay. That nobody meant the 8 is concluded from the signal; the person was not asked about each one.

The simulator shows only the cost of this rule, about 2 in 100 clicks near the edge, because it does not model the guessing. That is a gap in the simulator, not in the rule.

**Second recording: 1.9 minutes, 11 clicks,** with a small view in the corner that says when the hand leaves the picture ([HandWatch.cs](../src/Coflow.Core/HandWatch.cs)):

| | Before | With the view |
|---|---|---|
| Hand has the pointer and is fully visible | 51% | 84% |
| Hand at the bottom edge | 9% | 5% |

Two short recordings do not prove that the view caused this.

**Ten right-clicks made on purpose.** Asked to touch thumb and middle finger ten times, the person did so while it was recorded. The gap to the middle finger fell to 0.03 to 0.21, with the index finger still 0.4 to 0.5 away. The rule (`Middle`, `MiddleLead`) opens the menu once for each of them and never in the other minutes of real use. Two things went against what we expected:
- The model's guess of depth was wrong here. It put the index finger nearer to the thumb. Seen flat, the pinch was unmistakable. A rule built on depth would have failed.
- Holding a pinch for 2 seconds, the old way to right-click, had opened one menu in about 20 long pinches: fingers that hold drift apart.

## What changed in the app

Kept:
- No pinch while the wrist, the thumb or the index finger is cut off by the picture.
- A half closed pinch is ignored while the whole hand changes its shape.
- Single misread pictures no longer click.
- Quick double clicks arrive as two, on the same spot.
- The pointer no longer jumps back after a fist.
- A view of the hand in the corner, and a recorder that is off by default.

Tried and taken out:
- **A camera above the desk.** It needed its own limits, and those made the normal use worse. Removed completely.
- **Looser limits for folded fingers**, and **pinches in a hand that leans forward.** See finding 5.
- **The tuned limits** and **the network.** They wait for real recordings.

## Mistakes we made, so nobody repeats them

1. **"All tests passed" was read from the wrong output.** Networks that failed were reported as perfect, several times. Read the final count, and prove that the check can fail by giving it something bad.
2. **Tests were called "real hands".** The 74 hand tests are simulated. Some were rebuilt after faults seen in real use, but none plays a recording. Say where a number comes from.
3. **The networks learned the drawing, not the hand.** They recognised how the simulator draws a pinch. Inputs that gave this away were removed, and one kind of hand is never shown in training, only in the exam.
4. **Faults of the simulator were blamed on the app.** Hands that never touched and fingers bent wrongly when scrolling looked like bugs in Coflow. Check a surprising result with `trace=` before changing the app.
5. **A bigger run felt like progress.** After a few million points the answer stopped changing.
6. **Windows misjudged the load.** Processor time showed 5% while 24 threads were working. Judge by work done for each second. Low priority also parks a program on the slow cores of a hybrid processor.

## Run it yourself

```
cd windows/tools/handsim
dotnet build -c Release
handsim hour people=600                                   # an hour at the computer: start here
handsim people=3000 hands=bones                           # single actions; also hands=flat and hands=bent
handsim actions=out.json points=2097152                   # every gesture from every posture
handsim spread=out.json points=16777216 more=2            # all 21 joints, with measured coverage
handsim map=out.json things=1e7                           # every kind of failure and its conditions
handsim tune=best.json seconds=1500                       # better limits by trying
handsim real=<folder>                                     # your own recordings: what the corner view says
handsim real=<folder> replay                              # your own recordings through the rules as they are now
```

Any limit can be changed for a run by its name, for example `Part=0.12`. With `real=` and no folder it reads `%LOCALAPPDATA%\Coflow\hand\recordings`.

**Before a change to the rules goes in:** the unit tests pass, `hour` is not worse on at least 300 new hours, and every real recording has been replayed and each click that comes or goes has been looked at.

## Not in this repository

The recordings of a person's hand, the training data (about 10 GB), the trained networks and the raw output of the runs stay on the PC where they were made.

## Next

1. More recordings, also of other people, cameras and rooms. One person is not a sample.
2. Teach the simulator how the model guesses at the edge of the picture, from the numbers in finding 8.
3. Judge the tuned limits and the networks on recordings.
4. Double clicks and very quick taps: the weakest actions in every run.
5. Clicks while scratching or pointing: most of the wrong clicks that remain.
6. Check the limit for "too far away" (0.15 of the picture's shorter side). It rests on fewer than 50 pictures.

## The joints

Limits in degrees. Those of the wrist are averages of 120 healthy adults, the others are usual values for adults. The last joint of each finger follows the one before it, by about two thirds, because one tendon pulls both.

| Joint | Movement | From | To |
|---|---|---|---|
| Forearm | sideways | -60 | 40 |
| Forearm | up | 18 | 75 |
| Forearm | rolling, palm down to hand on its edge | -5 | 85 |
| Wrist | sideways | -28 | 19 |
| Wrist | down and up | -74 | 66 |
| Each of the four fingers | knuckle, back to bent | -20 | 90 |
| Each of the four fingers | middle joint | 0 | 100 |
| Each of the four fingers | spreading | -15 | 15 |
| Thumb | across the palm | -20 | 45 |
| Thumb | joint at the wrist | -20 | 40 |
| Thumb | middle joint | 0 | 55 |
| Thumb | last joint | 0 | 70 |
