cask "t3quota" do
  version "1.0.0"
  sha256 :no_check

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
