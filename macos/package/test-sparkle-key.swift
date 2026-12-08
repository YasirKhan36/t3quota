import CryptoKit
import Foundation

// Generates or reads a base64-encoded 32-byte Ed25519 private seed and prints its base64 public key.
// Used by tests and CI with disposable fixture keys; production keys stay outside the repository.
let args = Array(CommandLine.arguments.dropFirst())
guard args.count == 1 || (args.count == 2 && args[0] == "--generate") else {
    fatalError("Usage: swift test-sparkle-key.swift [--generate] seed-file")
}
let path = args.last!
let key: Curve25519.Signing.PrivateKey
if args.count == 2 {
    key = Curve25519.Signing.PrivateKey()
    let fd = open(path, O_WRONLY | O_CREAT | O_EXCL, S_IRUSR | S_IWUSR)
    guard fd >= 0 else { fatalError("Could not create the disposable seed file") }
    let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
    try file.write(contentsOf: key.rawRepresentation.base64EncodedData())
    try file.close()
} else {
    let file = try Data(contentsOf: URL(fileURLWithPath: path))
    guard let seed = Data(base64Encoded: file, options: .ignoreUnknownCharacters), seed.count == 32 else {
        fatalError("Expected a base64-encoded 32-byte seed")
    }
    key = try Curve25519.Signing.PrivateKey(rawRepresentation: seed)
}
print(key.publicKey.rawRepresentation.base64EncodedString())
