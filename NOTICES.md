# Sources

Coflow is MIT licensed. It builds on the projects below, all MIT. Their license files are in `licenses/`.

- **[OsmoDive by Shrey Vaughn](https://github.com/shreyvaughn/osmodive)**: Coflow is a fork of it. The rules in `windows/src/Coflow.Core` were ported from its Mac app, which this repository no longer holds.
- **[Freefall](https://github.com/walidboulanouar/freefall)**: command grammar in `Router.cs`, rules in `Safety.cs`, picture size and quality in `Glimpse.cs` (all rewritten).
- **[Opensky](https://github.com/saadkamal/opensky)**: spoken clean-up and follow-up scroll in `Router.cs` (rewritten).
- **[OpenSkydive by Nexting](https://github.com/Nexting-ai/open-skydive)**: ideas for checking the screen again before a click, and stopping when the owner takes over.
- **[OpenSkydive by nafisfaysal](https://github.com/nafisfaysal/OpenSkydive)**: speech code in the Mac app, which was removed; its license stays with the history.

The hand mouse uses MediaPipe's palm detection and hand landmark models by Google (Apache License 2.0), in the ONNX form from [OpenCV Zoo](https://github.com/opencv/opencv_zoo) (`windows/src/Coflow.App/hand/`, unchanged).

Downloaded on first use, not part of this repository: the NVIDIA Parakeet speech model and the Whisper model. Each has its own license.

Coflow is an independent project. It is not made or approved by OpenAI, Anthropic, NVIDIA or Microsoft.
