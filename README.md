# DoorPip

When someone is at the door, DoorPip shows your UniFi Protect camera in a corner of the screen while you watch Jellyfin.

- **Android TV:** the popup appears over any app, through [PiPup](https://github.com/desertblade/PiPup).
- **Browser:** the popup appears inside Jellyfin's web interface, including full screen.
  Over a video that the browser itself has put in full screen, it closes on its own instead of by its close button.
- Apps that don't load the web interface from your server, such as Swiftfin, can't show it.

Needs Jellyfin 12 and UniFi Protect with a local API key.

## Install

1. Each push to `main` is tested on a real Jellyfin 12.4 by GitHub, which publishes a release when the version is new.
   If the release step is refused, allow "Read and write permissions" under Settings > Actions > General, then run it again.
2. In Jellyfin, open Dashboard > Plugins > Repositories and add
   `https://raw.githubusercontent.com/AMadTurtle/Jellyfin-securityPIP/main/manifest.json`.
3. Install DoorPip from the catalog and restart Jellyfin.

## Set up

1. On the UniFi console, create a key under Settings > Control Plane > Integrations.
2. In DoorPip's settings, enter the console address and key, and save.
3. Tick your cameras, save, and press **Test** on one.

If an event doesn't make a popup, the settings page shows why in its list of each camera's latest event, for example
a camera that isn't ticked, a detection type that is off, or the cooldown. With debug logging on, the Jellyfin log says
so too.

### Snoozing

Each popup has buttons to snooze that camera for 15 minutes or an hour, or to pause all popups for one or four hours.
They apply only to that browser, and doorbell rings always show. DoorPip's settings page lists what's snoozed in that
browser, with a button to resume early. TV popups through PiPup aren't affected.

### Pausing for the doorbell

A doorbell ring pauses whatever is playing in Jellyfin's web interface, so you don't miss anything while you answer.
Press play to carry on. Other popups don't pause anything. Turn it off with **Pause what's playing when the doorbell
rings** in DoorPip's settings. Android TV apps keep playing, because PiPup can only show the popup.

### Third-party cameras

Protect only reports plain motion for third-party (ONVIF) cameras unless they go through an AI Port. Tick **Any motion**
in DoorPip's settings for those cameras. It also catches wind, shadows and headlights, so tick only the cameras you need
and lengthen the wait between detections if popups come too often.

### Live video

Without go2rtc you get still pictures, refreshed every second in a browser and sent once to a TV.
For live video, run [go2rtc](https://github.com/AlexxIT/go2rtc/releases) on the LAN and enter its address.
Browsers need to reach port 8555 on it; TVs also need 1984. Don't expose 1984 to the internet: it has no password by default.

### Android TV

Enter each TV as an address such as `192.168.1.60`, `192.168.1.60:7979`, `http://tv.lan` or an IPv6 address.
PiPup's port 7979 is used when none is given. Install PiPup, then allow it to draw over other apps:

    adb connect TV_ADDRESS
    adb shell appops set nl.rogro82.pipup SYSTEM_ALERT_WINDOW allow

### If rings don't arrive

Some Protect versions may not send rings to API keys. If people trigger popups but the button doesn't, add an alarm in
Protect's Alarm Manager: choose Ring as the trigger and Custom Webhook as the action, then paste the camera's
"Ring webhook" address from DoorPip's settings. Treat that address as a password.

## Release a new version

Raise `<Version>` in `Jellyfin.Plugin.DoorPip/Jellyfin.Plugin.DoorPip.csproj` by 0.1 and push to `main`.
The message of the commit that raises the version becomes the changelog. A push that changes the plugin code without raising the version fails the
build, so the change can't be silently left unreleased. If a release ever exists without a manifest entry, run the
Build workflow on `main` from the Actions tab: it adds the missing entry.
