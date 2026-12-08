cask "t3quota" do
  version "1.1.1"
  sha256 "34665ece3d32f8ac58b7a4b3670567fa5a03aa74088f1d8a2cc244a1df971ea4"

  url "https://github.com/YasirKhan36/t3quota/releases/download/v#{version}/t3quota-v#{version}-macos-universal.zip"
  name "t3quota"
  desc "Menu-bar quota monitor for T3 Code"
  homepage "https://github.com/YasirKhan36/t3quota"

  auto_updates true
  depends_on macos: ">= :sonoma"

  app "t3quota.app"

  uninstall quit: "local.t3quota"

  zap trash: [
    "~/Library/Preferences/local.t3quota.plist",
  ]
end
