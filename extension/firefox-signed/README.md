`firefox.xpi` is `extension/firefox`, packed by tools/pack-firefox.sh and signed by Mozilla (version 1.0.0). The Windows app comes with
it, because Firefox only takes a signed one. After a change to `extension/firefox`, give it a higher version, have Mozilla sign it
again and replace the file here. Without the file, FocusGuard treats Firefox as a browser the website rules can't reach.
