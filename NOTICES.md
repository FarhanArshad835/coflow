# Sources
OsmoDive is MIT licensed. It builds on four MIT projects. Their license files are in `Support/` and ship inside the app.
- **[OpenSkydive by nafisfaysal](https://github.com/nafisfaysal/OpenSkydive)**: `Sources/Dive/Speech/` (copied and trimmed).
- **[OpenSkydive by Nexting](https://github.com/Nexting-ai/open-skydive)**: ideas in `Screen.swift` and `Input.swift` (check again before a click, tagged events, stop when the owner takes over).
- **[Freefall](https://github.com/walidboulanouar/freefall)**: command grammar in `Router.swift`, rules in `Safety.swift` (rewritten in Swift). Picture size and quality in `Glimpse.swift`. Ideas in `NextTurn.swift` from its open pull requests 1974 (start the next turn while the screen settles) and 2728 (open the connection early). Ideas for the ChatGPT plan connection in `CodexSession.swift`.
- **[Opensky](https://github.com/saadkamal/opensky)**: spoken clean-up and follow-up scroll in `Router.swift` (rewritten in Swift). Ideas for the ChatGPT plan connection in `CodexSession.swift`.

Downloaded by `Support/setup-speech`, not part of this repository: the NVIDIA Parakeet TDT 0.6B v2 speech model and the `parakeet-mlx` package. Each has its own license.

OsmoDive is an independent project. It is not made or approved by OpenAI, Anthropic, NVIDIA or Apple.

The hand mouse on Windows uses MediaPipe's palm detection and hand landmark models by Google (Apache License 2.0), in the ONNX form from [OpenCV Zoo](https://github.com/opencv/opencv_zoo) (`windows/src/Coflow.App/hand/`, unchanged).

Head aiming uses the YuNet face detection model by Shiqi Yu and contributors (MIT License), from [OpenCV Zoo](https://github.com/opencv/opencv_zoo) (`windows/src/Coflow.App/hand/face.onnx`, unchanged on disk).
