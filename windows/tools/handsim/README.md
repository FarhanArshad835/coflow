# Simulated people for the hand mouse

What was found with it, and what a real hand showed that it missed: [docs/hand-mouse-research.md](../../docs/hand-mouse-research.md).

Thousands of simulated people click, double-click, right-click, drag and scroll, and in between relax, make fists, wave and talk with their
hands. The app's own `HandPointer` decides what that was. Their arm and fingers have real bones and joint limits (`Hand.cs`, the model of the
page "Hand reach on the desk"), seen by a camera from any angle; how they pinch (`Person.cs`) comes from what the owner's recorded use showed.

```
dotnet build -c Release
handsim people=2000                          # what goes right and wrong; why: by touch, speed, noise and so on
handsim show="Click:missed: gap"             # who failed like that; trace=<person>:<thing> shows it picture by picture
handsim causes people=1000                   # the same people, each time spared one difficulty: what does it cost?
handsim map=out.json things=1e9              # count every kind of failure, by every condition; python page.py page.html out.json
handsim tune=best.json seconds=1500          # better limits by trying, always on people nobody has seen
handsim sweep=out.json joints=3 step=1       # no chance: every 1, 2 or 3 joints together at every degree; shapes: between 17 whole hands
handsim spread=out.json points=268435456 more=2   # all 21 joints at once, evenly spread (Sobol), coverage measured on fresh poses
handsim hour people=600                      # an hour at the computer: how often it does something nobody meant
handsim actions=out.json points=2097152      # every gesture from every posture
handsim real=<folder> replay                 # the owner's own recordings through the rules as they are now
handsim sets=sets.json people=2000           # several sets of limits on the same people
handsim export=lesson.bin people=3000        # pictures and the truth, for teach.py
```

Any limit of `HandTuning` can be given by name.

These are simulated hands. They tell which failures exist, what causes them and whether a change helps; how often they happen to a real person
they do not tell. Recordings of a real hand (`real=<folder> replay`) and the tests rebuilt from real failures (`HandDailyTests`) have the last
word on every change.
