cask "t3quota" do
  version "1.1.0"
  sha256 "64631ea5bd27c43820a64cad39b43fb1b53d20c28f8f1d5ea56f29851c2bda2f"

  url "https://github.com/YasirKhan36/t3quota/releases/download/v#{version}/t3quota-v#{version}-macos-universal.zip"
  name "t3quota"
  desc "Menu-bar quota monitor for T3 Code"
  homepage "https://github.com/YasirKhan36/t3quota"

  depends_on macos: ">= :sonoma"

  app "t3quota.app"

  uninstall quit: "local.t3quota"

  zap trash: [
    "~/Library/Preferences/local.t3quota.plist",
  ]
end
