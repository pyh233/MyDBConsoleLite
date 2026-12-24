import Darwin

// Keep the .app directory (and its Dock alias) in place. Both directories
// are on the same volume, so a failed swap leaves the old bundle intact.
guard CommandLine.arguments.count == 3,
      renamex_np(CommandLine.arguments[1], CommandLine.arguments[2], UInt32(RENAME_SWAP)) == 0 else {
    perror("Unable to install the new app bundle")
    exit(1)
}
