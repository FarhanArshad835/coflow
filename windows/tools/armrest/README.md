# The armrest simulation

How far does the hand have to go for the hand mouse, with the elbow resting on the chair's armrest and never moving?

A simulated forearm and wrist move in front of a simulated camera, with trembling, camera noise and aim that is never exact. Coflow's own click rules (`HandPointer`) steer the pointer. The monitor (60 x 34 cm) is divided into 20 boxes. Each gets 720 tries at clicking a 1 cm button: forearm only, wrist only and both together, from the middle of the monitor and from anywhere. The last centimetre of every corner, and a laptop screen on the left (34 x 19 cm), are tried too.

![The monitor in 20 boxes, with the distance the hand goes for each](boxes.png)

- Every box and corner is reached. The hand goes 3.5 to 12 cm from where it rests. The top row takes the most, and a fist to bring the hand back in about half of the tries.
- The wrist alone is not enough: 68% of the clicks worked.
- Starting with the forearm a little lower (40 instead of 48 degrees) makes the top row easier: no fist from the middle.

The pushes were slowed until they matched 73 real reaches: 5.7, 7.8 and 9.6 cm of hand for short, medium and long jumps, against 6.4, 7.9 and 9.5 cm here. That holds for distances. The simulated person never clicks too early, so its 100% of clicks says nothing about a real hand.

```
dotnet run -c Release -- tries=120          # the 20 boxes and the corners, writes boxes.json
dotnet run -c Release -- top=1 start=40     # pointer speeds, from another starting height
dotnet run -c Release -- check=1            # distances, to hold against real ones
python page.py                              # boxes.html from boxes.json
```

Add `curve=<settings.json>` to use the speeds a Coflow has learned. The numbers above come from learned speeds, so a run without them differs a little.
