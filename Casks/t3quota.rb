cask "t3quota" do
  version "1.0.1"
  sha256 "2e0cd499ffe11292fb161cf9d3879232301d3f374fd80d8e42d1d04c24f0be94"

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
