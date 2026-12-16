# DoorPip

When someone is at the door, DoorPip shows your UniFi Protect camera in a corner of the screen while you watch Jellyfin.

- **Android TV:** the popup appears over any app, through [PiPup](https://github.com/desertblade/PiPup).
- **Browser:** the popup appears inside Jellyfin's web interface, including full screen.
- Apps that don't load the web interface from your server, such as Swiftfin, can't show it.

Needs Jellyfin 12 and UniFi Protect with a local API key.

## Install

1. Each push to `main` is built by GitHub, which publishes a release when the version is new.
   If the release step is refused, allow "Read and write permissions" under Settings > Actions > General, then run it again.
2. In Jellyfin, open Dashboard > Plugins > Repositories and add
   `https://raw.githubusercontent.com/AMadTurtle/Jellyfin-securityPIP/main/manifest.json`.
3. Install DoorPip from the catalog and restart Jellyfin.

## Set up

1. On the UniFi console, create a key under Settings > Control Plane > Integrations.
2. In DoorPip's settings, enter the console address and key, and save.
3. Tick your cameras, save, and press **Test** on one.

### Live video

Without go2rtc you get still pictures, refreshed every second in a browser and sent once to a TV.
For live video, run [go2rtc](https://github.com/AlexxIT/go2rtc/releases) on the LAN and enter its address.
Browsers need to reach port 8555 on it; TVs also need 1984. Don't expose 1984 to the internet: it has no password by default.

### Android TV

Install PiPup, then allow it to draw over other apps:

    adb connect TV_ADDRESS
    adb shell appops set nl.rogro82.pipup SYSTEM_ALERT_WINDOW allow

### If rings don't arrive

Some Protect versions may not send rings to API keys. If people trigger popups but the button doesn't, add an alarm in
Protect's Alarm Manager: choose Ring as the trigger and Custom Webhook as the action, then paste the camera's
"Ring webhook" address from DoorPip's settings. Treat that address as a password.

## Release a new version

Raise `<Version>` in `Jellyfin.Plugin.DoorPip/Jellyfin.Plugin.DoorPip.csproj` by 0.1 and push to `main`.
