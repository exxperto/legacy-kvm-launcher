# Protocol notes (why the launcher does what it does)

Notes collected while making a Supermicro X12-class board (ASPEED AST2600, ATEN iKVM
1.69.57, Redfish 1.21) work on a modern Windows machine. Useful if you want to port
the same ideas to another BMC, or to understand why the obvious approach fails.

## 1. The BMC does not serve plain jars

```
GET http://<bmc>/iKVM__V1.69.57.0x0.jar           -> 404
GET http://<bmc>/iKVM__V1.69.57.0x0.jar.pack.gz   -> 200, 3479388 bytes
```

The JNLP advertises `jnlp.packEnabled=true`. IcedTea-Web 1.8+ and OpenWebStart skip
Pack200 entirely, request the plain jar, get 404 and report:

```
LaunchException: Fatal: Initialization Error: Unknown Main-Class.
Could not determine the main class for this application.
```

The main class **is** in the JNLP (`<application-desc main-class="tw.com.aten.ikvm.KVMMain">`);
the loader simply never got a jar to read.

## 2. Plain HTTP works; TLS is not the problem

`keytool -printcert -sslserver <bmc>:443` succeeds with both JRE 8 and JDK 17 against
the self-signed `CN=IPMI, O=Super Micro Computer` certificate, so a modern JVM can
negotiate with the BMC. Downloading the jars over port 80 avoids the certificate
question entirely.

## 3. The client needs Java 8, not 11+

```
java.lang.NoClassDefFoundError: javax/xml/bind/DatatypeConverter
        at SOLMain$getchnlauthcap_client.run(Unknown Source)
        at KVMMain.main(Unknown Source)
```

JAXB was removed from the JDK in 11. On Java 8 the same client starts normally.

## 4. Native libraries must be on java.library.path

The nativelib jar (`libwin_x86_64__V1.0.23.jar`) contains `iKVM64.dll` and
`SharedLibrary64.dll`. Putting that jar on the classpath is not enough:

```
Error: no iKVM64 in java.library.path
```

Extract the DLLs to a folder and pass `-Djava.library.path=<that folder>`.

## 5. The client re-launches itself through javaws.exe

Stage 1 loads the native library, extracts `stunnel.exe` + `stunnel.conf` +
`server.crt` into `%TEMP%\<millis>\`, starts stunnel and then shells out to
`javaws.exe restart.jnlp` (native call, so no string is visible in the jar).
Without a javaws on `PATH` you get a MessageBox:

```
Не удается найти "javaws.exe"
```

The generated `stunnel.conf` shows the tunnel shape:

```
[ikvm]  accept = 127.0.0.1:<port>  connect = <bmc>:5900   verify = 3  CAfile = ...server.crt
[vm]    accept = 127.0.0.1:<port>  connect = <bmc>:623    verify = 3  CAfile = ...server.crt
```

So the KVM video goes over TLS to 5900 and virtual media to 623, both terminated
locally by stunnel.

**Workaround used here:** put a small `javaws.exe` on `PATH` that reads the arguments
out of the generated `restart.jnlp` and starts `KVMMain` on Java 8 directly. The JNLP
is deleted by the parent shortly after, so the shim copies it before parsing.

Also note: the client writes `server.crt` into `%TEMP%\<millis>\` without creating the
directory when it believes it is the second stage, so `java.io.tmpdir` must be a
directory the first stage has already prepared.

## 6. JNLP retrieval by Redfish

The web UI logs in through Redfish, not `cgi/login.cgi`:

```
POST /redfish/v1/SessionService/Sessions
     {"UserName":"...","Password":"..."}
  -> 201, X-Auth-Token: <token>     (401 on bad credentials)

GET  /cgi/url_redirect.cgi?url_name=jnlp_ikvm
     X-Auth-Token: <token>
  -> the JNLP
```

The token lives for minutes and the same JNLP cannot be reused indefinitely, which is
why the launcher can fetch a fresh one on demand instead of asking you to click through
the web UI every time.

## 7. One console session at a time

Both the BMC and the client behave badly with leftovers: a killed client can leave the
KVM session registered, and the next launch then exits silently. **Remote Control →
IKVM Reset** in the web UI clears it. Locally, the launcher kills stale `stunnel`
processes before starting.

## 8. Virtual media

ISO mounting is a feature of the vendor client, not of this launcher: inside the KVM
window use **Virtual Media → Virtual Media Wizard → ISO File → Connect**, then reboot
the host. The image is streamed from the machine running the console, so the KVM
session must stay open while the installer runs.
