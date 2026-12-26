# Put the app on an iPhone or Mac, and reach your server with Tailscale

For developers working from this repository on a Mac. To install a server for real use, see [deployment](deployment.md).

> **Use the `dev` branch.** The app and the demo server are developed there and may not be on `main` yet: `git switch dev && git pull`.

## Quick reference

Run `frk` from the `app` folder. Run `docker` from the top folder of the repository.

| To | Run |
| --- | --- |
| List phones and their IDs | `frk devices` |
| See which phone is which model | `xcrun devicectl list devices \| grep physical` |
| Install on an iPhone | `frk build --deploy <phone ID> --no-bump` |
| Build and open on this Mac | `frk build --deploy macos --no-bump` |
| Work with hot reload | `frk run <phone ID>` or `frk run macos` |
| Start the demo server | `docker compose -f deploy/demo/compose.yaml up --build --wait` |
| Share it with your own devices | `tailscale serve --bg 8080` |
| See the address to use | `tailscale serve status` |

**`--no-bump` keeps the build number as it is.** Without it, every `frk build` raises the number in `app/pubspec.yaml` and leaves that change uncommitted. `frk run` never changes it.

## Set up once

- **[`frk`](https://github.com/repasscloud/flutter-release-kit),** Flutter, Xcode and CocoaPods. `frk doctor`, run in the `app` folder, says what is missing.
- **Apple account:** in Xcode, open Settings, then Accounts, and sign in with an account that belongs to the RePass Cloud team. The project already names that team.
- **[Docker Desktop](https://www.docker.com/products/docker-desktop/) and [Tailscale](https://tailscale.com/download),** for the demo server.

## iPhone

### Connect it the first time
1. Connect the phone by cable, unlock it and tap **Trust**.
2. Open Xcode, then Window, then **Devices and Simulators**, and wait until the phone is ready.
3. On the phone, open Settings, then Privacy & Security, turn on **Developer Mode** and restart. The switch appears only after the phone has been connected to Xcode.

After that, Wi-Fi is enough if the phone and the Mac are on the same network.

### Find it
```sh
cd app
frk devices
```

The phone is under "Running / connected devices", with its ID at the end of the line. If two phones have the same name, use the ID: `frk` refuses a name that matches two devices. To see which ID is which model:

```sh
xcrun devicectl list devices | grep physical
```

### Install
Unlock the phone, then:

```sh
frk build --deploy <phone ID> --no-bump
```

This builds, signs, installs and opens the app. It installs over the version already there, so you stay signed in.

**Do not use `frk build ios` for this.** It makes an unsigned app that a phone will not accept.

## Mac
```sh
cd app
frk build --deploy macos --no-bump
```

This builds the app and opens it. To keep it, quit it and copy it to Applications. This replaces an older copy there:

```sh
ditto build/macos/Build/Products/Release/Custodia.app /Applications/Custodia.app
```

This build is for your own Mac. It is not signed with a Developer ID or notarised by Apple, so another Mac will block it.

## Demo server
```sh
docker compose -f deploy/demo/compose.yaml up --build --wait
docker compose -f deploy/demo/compose.yaml logs seed
```

- The first command starts the server at `http://localhost:8080`. After you pull new code, run it again to update the server. Your data is kept.
- The second shows the user names and the password, which is made on the first start. **Save the password then:** the log is lost when the containers are rebuilt.
- **PDF reports:** start it this way instead, every time. It downloads about 1 GB more.
  ```sh
  CUSTODIA_PDF_URL=http://pdf:3000 docker compose -f deploy/demo/compose.yaml --profile pdf up --build --wait
  ```
- **After the Mac restarts,** open Docker Desktop, then:
  ```sh
  docker compose -f deploy/demo/compose.yaml start db api
  ```
  Add `pdf` at the end if you use PDF reports.
- **`down --volumes` deletes all the demo data.** Use it only to start again from nothing.

## Tailscale
The app needs an HTTPS address for any server that is not on the same computer. Tailscale gives your Mac one that only devices in your own Tailscale network (your tailnet) can open. Nothing is opened to the internet.

### Set up once
1. Install Tailscale on the Mac and on the phone, and sign in to **the same account** on both.
2. In the [Tailscale admin console](https://login.tailscale.com/admin/dns), under DNS, turn on **MagicDNS**, then **Enable HTTPS**.

> **The Mac's Tailscale name becomes public.** Certificates are listed in a [public register](https://tailscale.com/docs/how-to/set-up-https-certificates). Others can see the name, but cannot connect. If it holds something private, such as your own name, rename the Mac under Machines in the console first.

### Share the server
With the demo server running:

```sh
tailscale serve --bg 8080
tailscale serve status
```

The second command prints the address, such as `https://my-mac.tail1234.ts.net`. The setting stays after a restart. To check it:

```sh
curl https://my-mac.tail1234.ts.net/health/ready
```

It should answer `Healthy`. The first request can take a few seconds while the certificate is made.

### Connect the app
1. On the phone, open Tailscale and check that it is **connected**.
2. Open Custodia, enter the full `https://` address, and sign in.

The app on the same Mac can use `http://localhost:8080` instead.

To stop sharing, run `tailscale serve reset`. It removes everything this Mac shares with `tailscale serve`, not only Custodia.

## If something goes wrong

| Problem | Try |
| --- | --- |
| The phone is not listed | Unlock it. Put both devices on the same Wi-Fi, or use the cable. Check that Developer Mode is on. |
| "more than one device is called ..." | Use the ID in place of the name. |
| Signing fails, or "No Account for Team" | In Xcode, open Settings, then Accounts, and sign in to the RePass Cloud team again. |
| It installs but does not open | Unlock the phone and open the app by hand. If iOS says the developer is not trusted, open Settings, General, VPN & Device Management. |
| The app cannot reach the server | On the phone, check that Tailscale is connected. On the Mac, check that it is awake, that Docker is running, and that `curl http://localhost:8080/health/ready` answers. |
| It works on the Mac but not on the phone | Compare the address with `tailscale serve status`. Renaming the Mac in Tailscale changes it. |
| `tailscale serve status` lists an old name too | `tailscale serve reset`, then `tailscale serve --bg 8080`. |
| `pubspec.yaml` changed by itself | A build without `--no-bump` raised the number. If that is the only change in the file, undo it with `git restore app/pubspec.yaml` from the top folder. |
