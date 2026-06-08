# ShokoDenDen 🐚

<p align="center">
  <img src="https://raw.githubusercontent.com/r33Cy/ShokoDenDen/assets/logo.png" alt="ShokoDenDen Logo" width="200"/>
  <br>
  <b><i>"Purupurupuru... New anime file detected!"</i></b>
  <br>
  <sub>An automated notification engine for Shoko Server, casting alerts to Discord, Gotify, Apprise, and more.</sub>
</p>

---

**ShokoDenDen** is a lightweight, background notification plugin built for **Shoko Server**. Just like the legendary Transponder Snails (*Den Den Mushi*) crossing the Grand Line, this plugin monitors your Shoko instance for incoming media, catches the file event the moment it lands, and broadcasts a beautiful rich notification to your communication platforms of choice.

If you’ve ever wanted your self-hosted setup to ping Discord the absolute *second* a new episode drops—complete with metadata, release group information, and series art—**ShokoDenDen** is your snail.

## ✨ Features

* 📡 **Multi-Target Broadcasting:** Native integration with **Discord Webhooks**, **Gotify**, **Apprise**, and generic custom JSON webhooks.
* ⚡ **Real-Time Event Triggers:** Hook into Shoko’s internal event system to push alerts during `File Detected`, `File Recognized`, or `Episode Grouped`.
* 🎨 **Rich Embed Customization:** Create gorgeous Discord embeds complete with custom hex colors, mention roles, thumbnail covers, and customizable text.
* 🪶 **Native & Resource-Light:** Written cleanly in C# to operate directly inside the Shoko Server plugin framework without spinning up heavy external scripts.

---