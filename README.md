# Legacy KVM Launcher

Windows GUI that launches legacy BMC Java remote consoles without Java Web Start.

If your server's BMC still ships its console as a `.jnlp` + Java applet, `javaws` on
a modern machine usually dies with *"Unknown Main-Class"* or a TLS error. This tool
short-circuits that whole stack: it fetches the JNLP (manually or straight from the
BMC over Redfish), pulls the vendor's client jars from the BMC itself, unpacks the
Pack200 archives, and starts the vendor client on a bundled-capable Java 8 with the
`javaws.exe` call shimmed out.

![Legacy KVM Launcher](docs/images/main-en.png)

<details>
<summary>Russian UI (same build, language switched in the app)</summary>

![Legacy KVM Launcher — Russian UI](docs/images/main-ru.png)

</details>

## Why this exists

A Supermicro X12/H12-class board (ASPEED AST2600, ATEN iKVM 1.69.5x) serves its
console as:

```xml
<jar href="iKVM__V1.69.57.0x0.jar" main="true"/>
<property name="jnlp.packEnabled" value="true"/>
```

Two things break at once:

1. The BMC publishes **only** `iKVM__V1.69.57.0x0.jar.pack.gz` — a plain request for
   the `.jar` returns 404.
2. IcedTea-Web 1.8+ and OpenWebStart **removed Pack200 support**. They ask for the
   plain jar, get 404, and report `Unknown Main-Class` — the jar never existed.

Even after unpacking by hand there are two more traps:

* the client needs `javax.xml.bind.DatatypeConverter`, removed from Java 11+ — so
  Java 8 is mandatory, not a preference;
* the client starts `stunnel` and then calls `javaws.exe restart.jnlp` through native
  code, so a plain `java -cp` launch looks for a javaws that isn't there.

Legacy KVM Launcher handles all four, and adds a Windows GUI, JNLP retrieval by
Redfish, credential storage, and localization.

## What it does

| Step | Detail |
| :--- | :--- |
| Sign in to the BMC (optional) | `POST /redfish/v1/SessionService/Sessions` with `{"UserName","Password"}`, then `GET /cgi/url_redirect.cgi?url_name=ikvm&url_type=jwsk` with `X-Auth-Token` |
| Get the JNLP | Automatic (above) or pick any `*.jnlp` you downloaded from the web UI |
| Prepare client files | Downloads `iKVM__*.jar.pack.gz` and `libwin_*__*.jar.pack.gz` from the BMC over HTTP, unpacks them with `unpack200`, extracts the native DLLs |
| Launch | Starts the client on Java 8 with `-Djava.library.path`, a shimmed `javaws.exe` on `PATH`, and a relocated `user.home` |
| Stop | Closes the KVM window and the stunnel tunnel, kills leftovers of previous sessions |
| iKVM Reset | Drops every iKVM session on the BMC (`POST /cgi/op.cgi`, `op=main_resetkvm`) — for a console stuck by a crashed client or held by someone else |

Nothing vendor-owned is redistributed: the jars are fetched from *your* BMC at first
run, exactly as the browser would.

## Requirements

* Windows 10/11, .NET Framework 4.x (ships with Windows)
* Network access to the BMC on 80/443/5900/623

Java 8 ships inside the release: `jre8\` next to the executable, and the **Java 8**
field points there by default. Nothing has to be installed. Another Java 8 can be
selected with **Browse…** (the choice sticks); Java 11+ will not work, because the
vendor client uses `javax.xml.bind`.

## Usage

1. Run `Legacy KVM Launcher.exe`.
2. Either fill in the BMC address/login/password and press **Sign in and get JNLP**,
   or press **Browse…** / drag a `launch.jnlp` onto the window.
3. Press **Launch console**. The KVM window appears in 5–10 seconds.
4. Mount an ISO inside the KVM window: **Virtual Media → Virtual Media Wizard →
   ISO File → Connect**, then **Power Control → Reset**.

Command line:

```
"Legacy KVM Launcher (console).exe" --prepare <launch.jnlp> [java.exe]   # download client files only
"Legacy KVM Launcher (console).exe" --bmc-test <host> <user> <password>  # test Redfish login + JNLP
"Legacy KVM Launcher.exe" --shot out.png [--lang ru|en]                  # render UI to PNG
```

## Configuration and data

Everything lives next to the executable:

```
sessions\launcher.ini      selected JNLP, java.exe, language, remembered flag
sessions\credentials.dat   login/password, encrypted with Windows DPAPI (current user)
sessions\launch.jnlp       last JNLP fetched from the BMC
sessions\logs\             launcher and JVM output
data\                      client jars and native DLLs pulled from the BMC
```

The token inside a JNLP expires within minutes. Both consoles allow a single session,
so a crashed client can leave the BMC "busy": use **Remote Control → IKVM Reset** in
the BMC web UI, then fetch a fresh JNLP.

## Interfaces: which java.exe and which language

* `jre8\bin\java.exe` next to the executable is used if present, otherwise the app
  probes IPMIView's JRE and typical install paths; you can always point it manually.
* Languages are plain files in `lang\`. Copy `en.txt`, translate the values, set
  `code` and `name` — the new language shows up in the selector without rebuilding.

## Building and releasing

```powershell
.\build.ps1      # compiles into dist\ and copies a local Java 8 into dist\jre8
.\release.ps1    # clean build + release\legacy-kvm-launcher-<version>-win64.zip, then unpacks it
```

`build.ps1` looks for a Java 8 runtime (IPMIView's JRE, `%ProgramFiles%\Java\jre1.8*`,
Adoptium, Zulu, `JAVA_HOME`) and copies it into `dist\jre8`, so the archive is
self-contained. Override the source with `-JreSource "<path to a JRE 8>"`, or pass
`-NoJre` to build without a runtime (the launcher will then use an installed Java 8).

Requires .NET Framework's `csc.exe` (always present on Windows) and a JDK 8+ for the
one 20-line Java launcher (`src\LaunchKVM.java`, compiled with `--release 8`). The
release archive still contains no vendor jars and no native DLLs — those are fetched
from the BMC at first run.

## Tested on

* Supermicro X12-class board, ASPEED AST2600, ATEN iKVM 1.69.57
  (`iKVM__V1.69.57.0x0.jar`), Redfish 1.21 — verified end to end on Windows 11:
  Redfish sign-in → `url_redirect.cgi?url_name=ikvm&url_type=jwsk` → client jars
  pulled from the BMC → `Java iKVM Viewer` window with a live 1024×768 screen (42 fps).
* Virtual Media is the vendor client's own feature and its menu is present in that
  session; mounting an ISO was not exercised in the verification run.

The mechanism is vendor-agnostic: any BMC whose console is a Java Web Start app with
Pack200-packed jars should work, as long as the JNLP lists its jars.

## Known limitations

* Windows only. The vendor client ships Windows natives; the launcher itself could be
  ported, but the shim and GUI are Windows-specific today.
* One console session at a time — a limitation of the BMC, not of the launcher.
* The client jar is compiled for Java 8 (class file 52). Building with a modern JDK is
  fine — `build.ps1` passes `--release 8` and verifies the result — but running on
  Java 11+ will fail.

## Similar projects

* [ipmi-connect](https://github.com/mhamzahkhan/ipmi-connect) — reimplements the KVM
  and virtual-media protocols in Go and serves the console in a browser. No Java at
  all, and the better long-term answer where its firmware families are covered.
* [ipmi-bmc-toolkit](https://github.com/dillonbrowne/ipmi-bmc-toolkit) — Docker
  desktop with Java 8 + icedtea-netx for the same class of BMCs.
* [smkvm](https://github.com/glennswest/smkvm), [chicken-aten-ikvm](https://github.com/thefloweringash/chicken-aten-ikvm) —
  native macOS viewers for ATEN iKVM.
* [kelleyk/noVNC](https://github.com/kelleyk/noVNC) — noVNC fork with ATEN iKVM support.

This project deliberately does not reimplement any protocol. That is its strength
(works on firmware nobody has reverse-engineered yet) and its weakness (it depends on
the vendor's Java client and on Java 8).

## Security

* The BMC certificate is not validated (they are self-signed), so use it on a trusted
  management network.
* Credentials for the automatic JNLP fetch are stored only when you tick the box, and
  encrypted with DPAPI for the current Windows user.
* Client jars are downloaded from your BMC over plain HTTP when HTTPS is not available
  for them; they are the same files the browser would hand to Java.

## License and trademarks

MIT — see [LICENSE](LICENSE). Vendor client jars, Java runtimes and firmware are not
part of this repository and are not redistributed; see [NOTICE](NOTICE).

Supermicro, ATEN, Dell, Vertiv/Avocent and ASPEED are trademarks of their respective
owners. The names are used only to describe compatibility. This project is not
affiliated with or endorsed by them.
